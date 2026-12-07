using Hangfire.Dashboard;

namespace HookRelay.Web.Hangfire;

/// <summary>
/// Admits every request. Only attached when <c>Hangfire:Dashboard:AllowAnonymous</c> is true; otherwise the
/// dashboard is not mapped at all (Hangfire's default filter would admit local requests).
/// </summary>
public sealed class AllowAllDashboardAuthorizationFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context) => true;
}
