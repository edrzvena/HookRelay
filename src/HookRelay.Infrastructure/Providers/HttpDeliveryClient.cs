using System.Diagnostics;
using System.Globalization;
using System.Text;
using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Providers;
using HookRelay.Core.Policies;
using HookRelay.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace HookRelay.Infrastructure.Providers;

public sealed class HttpDeliveryClient(HttpClient http, IOptions<DeliveryOptions> options, TimeProvider clock) : IDeliveryClient
{
    private readonly DeliveryOptions _options = options.Value;

    public async Task<DeliveryResult> SendAsync(OutboundRequest request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
        try
        {
            using var message = BuildMessage(request);
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            var (body, truncated) = await ReadBodyAsync(response, timeout.Token);
            var status = (int)response.StatusCode;
            var headers = response.Headers.Concat(response.Content.Headers)
                .SelectMany(h => h.Value.Select(v => new HeaderEntry(h.Key, v)))
                .ToList();
            var retryAfter = RetryAfterParser.Parse(
                response.Headers.TryGetValues("Retry-After", out var values) ? values.FirstOrDefault() : null,
                clock.GetUtcNow().UtcDateTime);

            return new DeliveryResult(
                response.IsSuccessStatusCode ? AttemptOutcome.Success : AttemptOutcome.HttpError,
                status, headers, body, truncated, retryAfter, null, sw.Elapsed);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var message = $"Timeout after {_options.TimeoutSeconds.ToString("0.###", CultureInfo.InvariantCulture)}s";
            return Failure(AttemptOutcome.Timeout, message, sw);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            var message = ex.InnerException is { } inner ? $"{ex.Message} ({inner.Message})" : ex.Message;
            return Failure(AttemptOutcome.NetworkError, message, sw);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Anything else from building or sending the request (invalid method, unsupported scheme, ...) is a
            // failed attempt like any other: recorded and retried with backoff, never thrown at the worker.
            return Failure(AttemptOutcome.NetworkError, $"{ex.GetType().Name}: {ex.Message}", sw);
        }
    }

    private static DeliveryResult Failure(AttemptOutcome outcome, string message, Stopwatch sw) =>
        new(outcome, null, [], null, false, null, message, sw.Elapsed);

    private static HttpRequestMessage BuildMessage(OutboundRequest request)
    {
        var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
        if (request.Body.Length > 0 || request.Method is "POST" or "PUT" or "PATCH")
        {
            message.Content = new ByteArrayContent(request.Body);
            if (request.ContentType is not null)
                message.Content.Headers.TryAddWithoutValidation("Content-Type", request.ContentType);
        }

        foreach (var h in request.Headers)
        {
            if (!message.Headers.TryAddWithoutValidation(h.Name, h.Value))
                message.Content?.Headers.TryAddWithoutValidation(h.Name, h.Value);
        }

        return message;
    }

    private async Task<(string Body, bool Truncated)> ReadBodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var limit = _options.MaxResponseBodyBytes;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[limit + 1];   // one extra byte tells "exactly at limit" from "more follows"
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) break;
            read += n;
        }

        var truncated = read > limit;
        return (Encoding.UTF8.GetString(buffer, 0, Math.Min(read, limit)), truncated);
    }
}
