namespace HookRelay.Web.Http;

public static class QueryFlags
{
    /// <summary>True for <c>?name=1</c> or <c>?name=true</c>; the default bool binder only accepts the latter.</summary>
    public static bool IsSet(this HttpRequest request, string name) =>
        request.Query[name].ToString() is "1" || bool.TryParse(request.Query[name], out var value) && value;
}
