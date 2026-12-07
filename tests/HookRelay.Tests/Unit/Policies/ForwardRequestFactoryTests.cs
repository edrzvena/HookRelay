using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Policies;

namespace HookRelay.Tests.Unit.Policies;

public class ForwardRequestFactoryTests
{
    private static ClaimedEvent Evt(string target = "https://t", string path = "", string query = "",
        IReadOnlyList<HeaderEntry>? headers = null, bool isTest = false) =>
        new(Guid.NewGuid(), Guid.NewGuid(), target, "POST", path, query, headers ?? [],
            [1, 2, 3], "application/json", 0, 0, AttemptTrigger.Automatic, isTest);

    [Theory]
    [InlineData("https://t/x",       "",          "",    "https://t/x")]
    [InlineData("https://t/x/",      "/orders/1", "a=1", "https://t/x/orders/1?a=1")]
    [InlineData("https://t/x/?k=v",  "/orders/1", "a=1", "https://t/x/orders/1?k=v&a=1")]
    [InlineData("https://t/x?k=v",   "",          "",    "https://t/x?k=v")]
    public void Composes_url(string target, string path, string query, string expected) =>
        Assert.Equal(expected, ForwardRequestFactory.Create(Evt(target: target, path: path, query: query), 1).Url.ToString());

    [Fact]
    public void Strips_hop_by_hop_host_length_type_and_spoofed_relay_headers_and_keeps_repeats()
    {
        var evt = Evt(headers: [new("Host","a"), new("Connection","keep-alive"), new("Transfer-Encoding","chunked"),
            new("Content-Length","5"), new("Content-Type","application/json"), new("X-HookRelay-Event-Id","spoof"),
            new("X-Tag","one"), new("X-Tag","two"), new("Stripe-Signature","t=1")]);
        var req = ForwardRequestFactory.Create(evt, attemptNumber: 3);

        Assert.Equal(["one", "two"], req.Headers.Where(h => h.Name == "X-Tag").Select(h => h.Value));
        Assert.Contains(new HeaderEntry("Stripe-Signature", "t=1"), req.Headers);
        Assert.DoesNotContain(req.Headers, h => h.Name is "Host" or "Connection" or "Transfer-Encoding" or "Content-Length" or "Content-Type");
        Assert.Equal([evt.Id.ToString()], req.Headers.Where(h => h.Name == "X-HookRelay-Event-Id").Select(h => h.Value));
        Assert.Equal(["3"], req.Headers.Where(h => h.Name == "X-HookRelay-Attempt").Select(h => h.Value));
        Assert.Equal("application/json", req.ContentType);
        Assert.Same(evt.Body, req.Body);
    }

    [Fact]
    public void Test_event_gets_test_header()
    {
        var req = ForwardRequestFactory.Create(Evt(isTest: true), attemptNumber: 1);

        Assert.Equal(["true"], req.Headers.Where(h => h.Name == "X-HookRelay-Test").Select(h => h.Value));
    }

    [Fact]
    public void Non_test_event_never_forwards_a_test_header_even_if_spoofed()
    {
        var req = ForwardRequestFactory.Create(Evt(headers: [new("X-HookRelay-Test", "true")]), attemptNumber: 1);

        Assert.DoesNotContain(req.Headers, h => h.Name.Equals("X-HookRelay-Test", StringComparison.OrdinalIgnoreCase));
    }
}
