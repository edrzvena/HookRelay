using System.Text.Json;
using System.Text.RegularExpressions;
using HookRelay.Simulator;
using Microsoft.Extensions.Time.Testing;

namespace HookRelay.Tests.Unit.Tools;

public class PaymentEventFactoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 30, 15, 123, TimeSpan.Zero);
    private static readonly string[] Types = ["payment.succeeded", "payment.failed", "refund.created"];
    private static readonly string[] Methods = ["qris", "va_bca", "va_bni", "ewallet_ovo", "card"];

    private static PaymentEventFactory Factory(int seed = 42) => new(new Random(seed), new FakeTimeProvider(Now));

    [Fact]
    public void Every_event_is_json_with_all_fields_in_range()
    {
        var factory = Factory();
        for (var i = 0; i < 500; i++)
        {
            using var doc = JsonDocument.Parse(factory.Next());
            var root = doc.RootElement;
            Assert.Matches(new Regex("^evt_[0-9a-f]{12}$"), root.GetProperty("id").GetString()!);
            Assert.Contains(root.GetProperty("type").GetString(), Types);
            Assert.Equal("2026-12-07T09:30:15.1230000Z", root.GetProperty("created_at").GetString());

            var data = root.GetProperty("data");
            Assert.Matches(new Regex(@"^ORD-\d{6}$"), data.GetProperty("order_id").GetString()!);
            var amount = data.GetProperty("amount").GetInt32();
            Assert.InRange(amount, 10_000, 5_000_000);
            Assert.Equal(0, amount % 500);
            Assert.Equal("IDR", data.GetProperty("currency").GetString());
            Assert.Contains(data.GetProperty("payment_method").GetString(), Methods);
        }
    }

    [Fact]
    public void Refund_references_an_order_produced_earlier()
    {
        var factory = Factory();
        var seen = new HashSet<string>();
        var refunds = 0;
        for (var i = 0; i < 500; i++)
        {
            using var doc = JsonDocument.Parse(factory.Next());
            var orderId = doc.RootElement.GetProperty("data").GetProperty("order_id").GetString()!;
            if (doc.RootElement.GetProperty("type").GetString() == "refund.created")
            {
                refunds++;
                Assert.Contains(orderId, seen);
            }
            seen.Add(orderId);
        }
        Assert.True(refunds > 0, "expected at least one refund in 500 events");
    }

    [Fact]
    public void Refund_pick_without_prior_order_falls_back_to_payment_succeeded()
    {
        // Always returns the top of every range, so the very first type pick lands in the refund band.
        var factory = new PaymentEventFactory(new MaxRandom(), new FakeTimeProvider(Now));
        using var doc = JsonDocument.Parse(factory.Next());
        Assert.Equal("payment.succeeded", doc.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public void Event_types_follow_70_15_15_weights()
    {
        var factory = Factory(7);
        var counts = Types.ToDictionary(t => t, _ => 0);
        const int n = 10_000;
        for (var i = 0; i < n; i++)
        {
            using var doc = JsonDocument.Parse(factory.Next());
            counts[doc.RootElement.GetProperty("type").GetString()!]++;
        }
        Assert.InRange(counts["payment.succeeded"] / (double)n, 0.67, 0.73);
        Assert.InRange(counts["payment.failed"] / (double)n, 0.12, 0.18);
        Assert.InRange(counts["refund.created"] / (double)n, 0.12, 0.18);
    }

    [Fact]
    public void Event_ids_are_unique()
    {
        var factory = Factory();
        var ids = Enumerable.Range(0, 1_000)
            .Select(_ => JsonDocument.Parse(factory.Next()).RootElement.GetProperty("id").GetString())
            .ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    private sealed class MaxRandom : Random
    {
        public override int Next(int maxValue) => maxValue - 1;
        public override int Next(int minValue, int maxValue) => maxValue - 1;
        public override void NextBytes(byte[] buffer) => Array.Fill(buffer, (byte)0xab);
        public override void NextBytes(Span<byte> buffer) => buffer.Fill(0xab);
    }
}
