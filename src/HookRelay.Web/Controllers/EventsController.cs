using HookRelay.Core.Dtos;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Services;
using HookRelay.Web.Formatting;
using HookRelay.Web.Http;
using HookRelay.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace HookRelay.Web.Controllers;

[Route("events")]
public class EventsController(IEventService events, IEndpointService endpoints) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(EventStatus? status, Guid? endpointId, int page, CancellationToken ct)
    {
        var result = await events.GetPageAsync(new EventFilter(status, endpointId, page), ct);
        // The filter dropdown is not part of the polled fragment, so a poll needs no endpoint query at all.
        var isPartial = Request.IsSet("partial");
        IReadOnlyList<EndpointNameDto> names = isPartial ? [] : await endpoints.ListNamesAsync(ct);
        var model = new EventsIndexViewModel(result, status, endpointId, names);
        return isPartial ? PartialView("_List", model) : View(model);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id, CancellationToken ct)
    {
        var detail = await events.GetDetailAsync(id, ct);
        // The polled fragment omits the request body, so skip formatting it.
        if (Request.IsSet("partial"))
            return PartialView("_Live", detail);
        return View(new EventDetailViewModel(detail, BodyFormatter.Format(detail.Body, detail.ContentType)));
    }

    [HttpPost("{id:guid}/replay")]
    public async Task<IActionResult> Replay(Guid id, CancellationToken ct)
    {
        await events.ReplayAsync(id, ct);
        TempData["Success"] = "Event requeued for delivery.";
        return RedirectToAction(nameof(Details), new { id });
    }
}
