using System.Globalization;
using System.Text.Json;

namespace HookRelay.Simulator;

/// <summary>
/// Builds payment-gateway style webhook payloads (amounts in IDR). Types are weighted 70/15/15
/// (succeeded / failed / refund); a refund always points at an order this factory already paid,
/// and falls back to <c>payment.succeeded</c> while there is none.
/// </summary>
public sealed class PaymentEventFactory(Random rng, TimeProvider time)
{
    private static readonly string[] PaymentMethods = ["qris", "va_bca", "va_bni", "ewallet_ovo", "card"];

    private readonly List<PaidOrder> _paid = [];

    public string Next()
    {
        var pick = rng.Next(100);
        var type = pick < 70 ? "payment.succeeded" : pick < 85 ? "payment.failed" : "refund.created";
        if (type == "refund.created" && _paid.Count == 0) type = "payment.succeeded";

        PaidOrder order;
        if (type == "refund.created")
        {
            order = _paid[rng.Next(_paid.Count)];
        }
        else
        {
            order = new PaidOrder(
                "ORD-" + rng.Next(1_000_000).ToString("D6", CultureInfo.InvariantCulture),
                rng.Next(20, 10_001) * 500,                       // 10,000 .. 5,000,000 in steps of 500
                PaymentMethods[rng.Next(PaymentMethods.Length)]);
            if (type == "payment.succeeded") _paid.Add(order);
        }

        Span<byte> idBytes = stackalloc byte[6];
        rng.NextBytes(idBytes);

        return JsonSerializer.Serialize(new
        {
            id = "evt_" + Convert.ToHexStringLower(idBytes),
            type,
            created_at = time.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            data = new
            {
                order_id = order.OrderId,
                amount = order.Amount,
                currency = "IDR",
                payment_method = order.PaymentMethod
            }
        });
    }

    private sealed record PaidOrder(string OrderId, int Amount, string PaymentMethod);
}
