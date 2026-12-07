using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Exceptions;
using HookRelay.Core.Interfaces.Services;
using Microsoft.AspNetCore.Http.Features;

namespace HookRelay.Web.Endpoints;

public static class IngestEndpoints
{
    public const int DefaultMaxBodyBytes = 1_048_576;

    public static IEndpointRouteBuilder MapIngest(this IEndpointRouteBuilder app)
    {
        app.Map("/in/{token}/{**path}", HandleAsync);
        return app;
    }

    private static async Task<IResult> HandleAsync(
        HttpContext http,
        string token,
        string? path,
        IIngestService ingest,
        IConfiguration config,
        ILogger<IngestLog> logger)
    {
        var limit = config.GetValue("Ingest:MaxBodyBytes", DefaultMaxBodyBytes);
        var request = http.Request;

        if (HasDotSegment(path))
            return Results.Problem("Dot segments are not allowed in the sub-path.", statusCode: StatusCodes.Status400BadRequest);

        var sizeFeature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = limit;
        if (request.ContentLength > limit) return TooLarge(limit);

        byte[] body;
        try
        {
            body = await ReadCappedAsync(request.Body, limit, http.RequestAborted);
        }
        catch (BodyTooLargeException)
        {
            return TooLarge(limit);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge(limit);
        }

        var headers = request.Headers
            .SelectMany(h => h.Value.Select(v => new HeaderEntry(h.Key, v ?? string.Empty)))
            .ToList();
        var webhook = new IncomingWebhook(
            token,
            request.Method,
            string.IsNullOrEmpty(path) ? string.Empty : "/" + path,
            request.QueryString.Value?.TrimStart('?') ?? string.Empty,
            headers,
            body,
            request.ContentType,
            http.Connection.RemoteIpAddress?.ToString());

        try
        {
            // The response is written only after the event is committed.
            var eventId = await ingest.IngestAsync(webhook, http.RequestAborted);
            return Results.Json(new { eventId });
        }
        catch (NotFoundException)
        {
            return Results.NotFound();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to store incoming webhook for token {Token}.", token);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static IResult TooLarge(int limit) =>
        Results.Problem($"Body exceeds the {limit} byte limit.", statusCode: StatusCodes.Status413PayloadTooLarge);

    private static async Task<byte[]> ReadCappedAsync(Stream stream, int limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit) throw new BodyTooLargeException();
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// True when the sub-path has a "." or ".." segment after percent-decoding (repeated until stable, because the
    /// forwarding Uri would decode again and normalize it, escaping the target's base path).
    /// </summary>
    private static bool HasDotSegment(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var current = path;
        for (var i = 0; i < 5; i++)
        {
            if (current.Split('/', '\\').Any(s => s is "." or "..")) return true;
            var decoded = Uri.UnescapeDataString(current);
            if (decoded == current) return false;
            current = decoded;
        }
        return true;   // still decoding after 5 rounds: not a legitimate path
    }

    private sealed class BodyTooLargeException : Exception;

    /// <summary>Logger category marker.</summary>
    public sealed class IngestLog;
}
