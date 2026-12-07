using HookRelay.Core.Dtos;
using HookRelay.Core.Exceptions;
using HookRelay.Core.Interfaces.Services;
using HookRelay.Web.Endpoints;
using HookRelay.Web.Filters;
using HookRelay.Web.Http;
using HookRelay.Web.TestEvents;
using HookRelay.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace HookRelay.Web.Controllers;

[Route("endpoints")]
public class EndpointsController(
    IEndpointService endpoints, IEventService events, IIngestService ingest, IConfiguration config, TimeProvider clock)
    : Controller
{
    private const string SuccessKey = "Success";

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var all = await endpoints.ListAsync(ct);
        var model = new EndpointsIndexViewModel(
            all.Where(e => e.Endpoint.ArchivedAt is null).ToList(),
            all.Where(e => e.Endpoint.ArchivedAt is not null).ToList(),
            Request.IsSet("archived"),
            $"{Request.Scheme}://{Request.Host}");
        return Request.IsSet("partial") ? PartialView("_List", model) : View(model);
    }

    [HttpGet("create")]
    public IActionResult Create() => View(new EndpointFormViewModel());

    [HttpPost("create")]
    public async Task<IActionResult> Create(EndpointFormViewModel form, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(form);
        try
        {
            var created = await endpoints.CreateAsync(new SaveEndpointRequest(form.Name, form.TargetUrl), ct);
            TempData[SuccessKey] = $"Endpoint \"{created.Name}\" created.";
            return RedirectToAction(nameof(Index));
        }
        catch (BusinessException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return View(form);
        }
    }

    [HttpGet("{id:guid}/edit")]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var endpoint = await endpoints.GetAsync(id, ct);
        if (endpoint.ArchivedAt is not null)
        {
            TempData[ServiceExceptionFilter.ErrorKey] = "Endpoint is archived.";
            return RedirectToAction(nameof(Index));
        }
        ViewData["Endpoint"] = endpoint;
        return View(new EndpointFormViewModel { Name = endpoint.Name, TargetUrl = endpoint.TargetUrl });
    }

    [HttpPost("{id:guid}/edit")]
    public async Task<IActionResult> Edit(Guid id, EndpointFormViewModel form, CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            try
            {
                await endpoints.UpdateAsync(id, new SaveEndpointRequest(form.Name, form.TargetUrl), ct);
                TempData[SuccessKey] = "Endpoint saved.";
                return RedirectToAction(nameof(Index));
            }
            catch (BusinessException ex) when (ex is not NotFoundException)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
            }
        }
        ViewData["Endpoint"] = await endpoints.GetAsync(id, ct);
        return View(form);
    }

    [HttpPost("{id:guid}/pause")]
    public async Task<IActionResult> Pause(Guid id, CancellationToken ct)
    {
        await endpoints.SetPausedAsync(id, true, ct);
        TempData[SuccessKey] = "Endpoint paused. Incoming webhooks are still stored but not delivered.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/resume")]
    public async Task<IActionResult> Resume(Guid id, CancellationToken ct)
    {
        await endpoints.SetPausedAsync(id, false, ct);
        TempData[SuccessKey] = "Endpoint resumed.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/archive")]
    public async Task<IActionResult> Archive(Guid id, CancellationToken ct)
    {
        await endpoints.ArchiveAsync(id, ct);
        TempData[SuccessKey] = "Endpoint archived.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet("{id:guid}/test")]
    public async Task<IActionResult> SendTest(Guid id, string? template, CancellationToken ct)
    {
        var endpoint = await endpoints.GetAsync(id, ct);
        if (endpoint.ArchivedAt is not null)
        {
            TempData[ServiceExceptionFilter.ErrorKey] = "Endpoint is archived.";
            return RedirectToAction(nameof(Index));
        }
        var name = TestEventTemplates.Normalize(template);
        return View(ForEndpoint(endpoint, new SendTestEventViewModel
        {
            Template = name,
            Body = TestEventTemplates.Build(name, Random.Shared, clock.GetUtcNow().UtcDateTime)
        }));
    }

    [HttpPost("{id:guid}/test")]
    public async Task<IActionResult> SendTest(Guid id, SendTestEventViewModel form, CancellationToken ct)
    {
        var endpoint = await endpoints.GetAsync(id, ct);
        form.Template = TestEventTemplates.Normalize(form.Template);
        if (!ModelState.IsValid) return View(ForEndpoint(endpoint, form));

        var body = System.Text.Encoding.UTF8.GetBytes(form.Body);
        var limit = config.GetValue("Ingest:MaxBodyBytes", IngestEndpoints.DefaultMaxBodyBytes);
        if (body.Length > limit)
        {
            ModelState.AddModelError(nameof(form.Body), $"Body is larger than {limit} bytes.");
            return View(ForEndpoint(endpoint, form));
        }

        try
        {
            var eventId = await ingest.SendTestAsync(id, body, ct);
            TempData[SuccessKey] = "Test event sent.";
            return RedirectToAction("Details", "Events", new { id = eventId });
        }
        catch (BusinessException ex) when (ex is not NotFoundException)
        {
            ModelState.AddModelError(nameof(form.Body), ex.Message);
            return View(ForEndpoint(endpoint, form));
        }
    }

    private static SendTestEventViewModel ForEndpoint(EndpointDto endpoint, SendTestEventViewModel model)
    {
        model.EndpointId = endpoint.Id;
        model.EndpointName = endpoint.Name;
        model.IsPaused = endpoint.IsPaused;
        return model;
    }

    [HttpPost("{id:guid}/replay-failed")]
    public async Task<IActionResult> ReplayFailed(Guid id, CancellationToken ct)
    {
        var count = await events.ReplayFailedAsync(id, ct);
        TempData[SuccessKey] = count == 1 ? "1 failed event requeued." : $"{count} failed events requeued.";
        return RedirectToAction(nameof(Index));
    }
}
