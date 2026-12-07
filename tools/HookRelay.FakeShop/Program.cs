using System.Text.Json;
using HookRelay.FakeShop;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ShopState>();
builder.Services.AddSingleton<Func<double>>(_ => Random.Shared.NextDouble);
builder.Services.AddSingleton(TimeProvider.System);

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/webhooks/payments", async (
    HttpRequest request,
    ShopState state,
    Func<double> random,
    TimeProvider time,
    IConfiguration config) =>
{
    switch (state.Mode)
    {
        case ShopMode.Down:
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        case ShopMode.Reject:
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        case ShopMode.RateLimited:
            request.HttpContext.Response.Headers.RetryAfter =
                (config.GetValue("FakeShop:RetryAfterSeconds", 10)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        case ShopMode.Slow:
            await Task.Delay(
                TimeSpan.FromSeconds(config.GetValue("FakeShop:SlowDelaySeconds", 15.0)),
                request.HttpContext.RequestAborted);
            break;
        case ShopMode.Flaky when random() < 0.5:
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
    }

    using var reader = new StreamReader(request.Body);
    var body = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
    var (type, orderId, amount) = ParsePayment(body);
    var eventId = request.Headers["X-HookRelay-Event-Id"].ToString();
    var hasEventId = !string.IsNullOrWhiteSpace(eventId);
    state.TryRecord(
        new ReceivedOrder(hasEventId ? eventId : "unknown", type, orderId, amount, time.GetUtcNow().UtcDateTime),
        deduplicate: hasEventId);
    return Results.Ok();
});

app.MapGet("/api/state", (ShopState state) =>
{
    var snapshot = state.Snapshot();
    return Results.Json(new
    {
        mode = snapshot.Mode.ToString(),
        modes = Enum.GetNames<ShopMode>(),
        duplicatesIgnored = snapshot.DuplicatesIgnored,
        orders = snapshot.Orders,
    }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
});

app.MapPost("/api/mode/{mode}", (string mode, ShopState state) =>
{
    if (!Enum.TryParse<ShopMode>(mode, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
    {
        return Results.BadRequest($"Unknown mode '{mode}'.");
    }

    state.Mode = parsed;
    return Results.NoContent();
});

app.Run();

static (string Type, string OrderId, string Amount) ParsePayment(string body)
{
    try
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var type = Text(root, "type");
        string orderId = "unknown", amount = "unknown";
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
        {
            orderId = Text(data, "order_id");
            amount = Text(data, "amount");
        }

        return (type, orderId, amount);
    }
    catch (JsonException)
    {
        return ("unknown", "unknown", "unknown");
    }

    static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? Truncate(v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText())
            : "unknown";

    static string Truncate(string s) => s.Length <= 200 ? s : s[..200];
}
