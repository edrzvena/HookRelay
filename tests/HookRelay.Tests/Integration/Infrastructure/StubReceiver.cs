using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HookRelay.Tests.Integration.Infrastructure;

public sealed record ReceivedRequest(
    string Method, string PathAndQuery, IReadOnlyList<KeyValuePair<string, string>> Headers, byte[] Body)
{
    public IEnumerable<string> HeaderValues(string name) =>
        Headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value);
}

/// <summary>
/// A real Kestrel app on 127.0.0.1 and a random port that records every request and answers as scripted.
/// Share one per test class (<c>IClassFixture</c>) and call <see cref="Reset"/> per test.
/// </summary>
public sealed class StubReceiver : IAsyncLifetime
{
    private WebApplication? _app;
    private readonly ConcurrentQueue<ReceivedRequest> _received = new();

    public Uri BaseAddress { get; private set; } = null!;

    public IReadOnlyList<ReceivedRequest> Received => [.. _received];

    /// <summary>Scripts the answer for each request; defaults to 200 OK with an empty body.</summary>
    public Func<ReceivedRequest, HttpContext, Task> Respond { get; set; } = DefaultRespond;

    public void Reset()
    {
        _received.Clear();
        Respond = DefaultRespond;
    }

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.Run(async ctx =>
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
            var headers = ctx.Request.Headers
                .SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v ?? string.Empty)))
                .ToList();
            var received = new ReceivedRequest(
                ctx.Request.Method, ctx.Request.Path + ctx.Request.QueryString, headers, ms.ToArray());
            _received.Enqueue(received);
            await Respond(received, ctx);
        });
        await _app.StartAsync();
        BaseAddress = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
    }

    private static Task DefaultRespond(ReceivedRequest request, HttpContext ctx)
    {
        ctx.Response.StatusCode = 200;
        return Task.CompletedTask;
    }
}
