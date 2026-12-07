using System.Diagnostics;
using HookRelay.Core.Interfaces.Services;
using HookRelay.Web.Http;
using HookRelay.Web.Models;
using Microsoft.AspNetCore.Mvc;

namespace HookRelay.Web.Controllers;

public class HomeController(IEventService events) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var stats = await events.GetStatsAsync(ct);
        return Request.IsSet("partial") ? PartialView("_Stats", stats) : View(stats);
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() =>
        View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
}
