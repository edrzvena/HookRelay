using System.Globalization;
using System.Text.Json;

namespace HookRelay.Web.TestEvents;

/// <summary>
/// Sample payloads for the dashboard's "Send test event" form, in the same payment-gateway shape the Simulator sends
/// (amounts in IDR). Ids and amounts are randomized on every call.
/// </summary>
public static class TestEventTemplates
{
    public const string Default = "payment.succeeded";
    public const string Custom = "custom";

    private static readonly string[] PaymentMethods = ["qris", "va_bca", "va_bni", "ewallet_ovo", "card"];
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static IReadOnlyList<string> Names { get; } = [Default, "payment.failed", "refund.created", Custom];

    public static string Normalize(string? name) => name is not null && Names.Contains(name) ? name : Default;

    public static string Build(string name, Random rng, DateTime nowUtc)
    {
        name = Normalize(name);
        if (name == Custom) return "{}";

        Span<byte> idBytes = stackalloc byte[6];
        rng.NextBytes(idBytes);
        var timestamp = nowUtc.ToString("O", CultureInfo.InvariantCulture);
        var data = new Dictionary<string, object>
        {
            ["order_id"] = "ORD-" + rng.Next(1_000_000).ToString("D6", CultureInfo.InvariantCulture),
            ["amount"] = rng.Next(20, 10_001) * 500,                 // 10,000 .. 5,000,000 in steps of 500
            ["currency"] = "IDR",
            ["payment_method"] = PaymentMethods[rng.Next(PaymentMethods.Length)]
        };
        if (name == "refund.created") data["refunded_at"] = timestamp;

        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["id"] = "evt_" + Convert.ToHexStringLower(idBytes),
            ["type"] = name,
            ["created_at"] = timestamp,
            ["data"] = data
        }, Indented);
    }
}
