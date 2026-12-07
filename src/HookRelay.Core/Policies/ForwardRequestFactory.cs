using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;

namespace HookRelay.Core.Policies;

public static class ForwardRequestFactory
{
    private const string RelayPrefix = "X-HookRelay-";

    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "Proxy-Connection",
        "TE", "Trailer", "Transfer-Encoding", "Upgrade", "Host", "Content-Length", "Content-Type",
    };

    public static OutboundRequest Create(ClaimedEvent evt, int attemptNumber)
    {
        var headers = evt.Headers
            .Where(h => !Excluded.Contains(h.Name) && !h.Name.StartsWith(RelayPrefix, StringComparison.OrdinalIgnoreCase))
            .Append(new HeaderEntry(RelayPrefix + "Event-Id", evt.Id.ToString()))
            .Append(new HeaderEntry(RelayPrefix + "Attempt", attemptNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();
        if (evt.IsTest) headers.Add(new HeaderEntry(RelayPrefix + "Test", "true"));

        return new OutboundRequest(evt.Method, BuildUrl(evt), headers, evt.Body, evt.ContentType);
    }

    private static Uri BuildUrl(ClaimedEvent evt)
    {
        var builder = new UriBuilder(evt.TargetUrl);
        builder.Path = builder.Path.TrimEnd('/') + evt.Path;
        var targetQuery = builder.Query.TrimStart('?');
        builder.Query = string.Join('&', new[] { targetQuery, evt.QueryString }.Where(q => q.Length > 0));
        return builder.Uri;
    }
}
