using System.Text.Json;
using System.Text.RegularExpressions;
using HookRelay.Web.TestEvents;

namespace HookRelay.Tests.Unit.Web;

public class TestEventTemplatesTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Every_template_builds_valid_json()
    {
        foreach (var name in TestEventTemplates.Names)
        {
            using var _ = JsonDocument.Parse(TestEventTemplates.Build(name, new Random(1), Now));
        }
    }

    [Theory]
    [InlineData("payment.succeeded")]
    [InlineData("payment.failed")]
    [InlineData("refund.created")]
    public void Payment_templates_have_the_simulator_shape(string name)
    {
        for (var seed = 0; seed < 50; seed++)
        {
            using var doc = JsonDocument.Parse(TestEventTemplates.Build(name, new Random(seed), Now));
            var root = doc.RootElement;
            Assert.Equal(name, root.GetProperty("type").GetString());
            Assert.Matches(new Regex("^evt_[0-9a-f]{12}$"), root.GetProperty("id").GetString()!);
            Assert.Equal("2026-12-07T09:00:00.0000000Z", root.GetProperty("created_at").GetString());
            var data = root.GetProperty("data");
            Assert.Matches(new Regex(@"^ORD-\d{6}$"), data.GetProperty("order_id").GetString()!);
            var amount = data.GetProperty("amount").GetInt32();
            Assert.InRange(amount, 10_000, 5_000_000);
            Assert.Equal(0, amount % 500);
            Assert.Equal("IDR", data.GetProperty("currency").GetString());
        }
    }

    [Fact]
    public void Refund_has_refunded_at()
    {
        using var doc = JsonDocument.Parse(TestEventTemplates.Build("refund.created", new Random(1), Now));
        Assert.Equal("2026-12-07T09:00:00.0000000Z", doc.RootElement.GetProperty("data").GetProperty("refunded_at").GetString());
    }

    [Fact]
    public void Custom_is_an_empty_object()
    {
        using var doc = JsonDocument.Parse(TestEventTemplates.Build("custom", new Random(1), Now));
        Assert.Empty(doc.RootElement.EnumerateObject());
    }

    [Theory]
    [InlineData("nope")]
    [InlineData(null)]
    [InlineData("")]
    public void Unknown_name_normalizes_to_payment_succeeded(string? name) =>
        Assert.Equal("payment.succeeded", TestEventTemplates.Normalize(name));

    [Fact]
    public void Known_name_is_kept() =>
        Assert.Equal("refund.created", TestEventTemplates.Normalize("refund.created"));
}
