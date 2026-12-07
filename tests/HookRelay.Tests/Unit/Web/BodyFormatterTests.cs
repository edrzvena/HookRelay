using System.Text;
using HookRelay.Web.Formatting;

namespace HookRelay.Tests.Unit.Web;

public class BodyFormatterTests
{
    [Fact]
    public void Pretty_prints_json()
    {
        var result = BodyFormatter.Format(Encoding.UTF8.GetBytes("""{"a":1}"""), "application/json; charset=utf-8");

        Assert.Equal(BodyKind.Json, result.Kind);
        Assert.Contains("\"a\": 1", result.Display);
        Assert.Contains('\n', result.Display);
        Assert.Equal(7, result.SizeBytes);
    }

    [Fact]
    public void Plus_json_media_type_is_json()
    {
        var result = BodyFormatter.Format(Encoding.UTF8.GetBytes("[1]"), "application/vnd.api+json");
        Assert.Equal(BodyKind.Json, result.Kind);
    }

    [Fact]
    public void Json_display_keeps_html_characters_literal_for_the_view_to_encode()
    {
        var result = BodyFormatter.Format(Encoding.UTF8.GetBytes("""{"a":"<b>"}"""), "application/json");
        Assert.Contains("<b>", result.Display);
    }

    [Fact]
    public void Invalid_json_with_json_type_falls_back_to_text()
    {
        var result = BodyFormatter.Format(Encoding.UTF8.GetBytes("{not json"), "application/json");

        Assert.Equal(BodyKind.Text, result.Kind);
        Assert.Equal("{not json", result.Display);
    }

    [Fact]
    public void Form_body_is_text()
    {
        var result = BodyFormatter.Format(Encoding.UTF8.GetBytes("a=1&b=%3Cx%3E"), "application/x-www-form-urlencoded");

        Assert.Equal(BodyKind.Text, result.Kind);
        Assert.Equal("a=1&b=%3Cx%3E", result.Display);
    }

    [Fact]
    public void Valid_json_without_json_type_is_plain_text()
    {
        var result = BodyFormatter.Format(Encoding.UTF8.GetBytes("""{"a":1}"""), "text/plain");

        Assert.Equal(BodyKind.Text, result.Kind);
        Assert.Equal("""{"a":1}""", result.Display);
    }

    [Fact]
    public void Utf8_body_without_content_type_is_text()
    {
        var result = BodyFormatter.Format(Encoding.UTF8.GetBytes("héllo"), null);
        Assert.Equal(BodyKind.Text, result.Kind);
        Assert.Equal("héllo", result.Display);
    }

    [Fact]
    public void Gzip_bytes_are_binary_base64()
    {
        byte[] gzip = [0x1f, 0x8b, 0x08, 0x00, 0xff, 0xfe];

        var result = BodyFormatter.Format(gzip, "application/gzip");

        Assert.Equal(BodyKind.Binary, result.Kind);
        Assert.Equal(Convert.ToBase64String(gzip), result.Display);
        Assert.Equal(6, result.SizeBytes);
    }

    [Fact]
    public void Invalid_utf8_with_text_type_is_binary()
    {
        var result = BodyFormatter.Format([0xff, 0xfe, 0xfd], "text/plain");
        Assert.Equal(BodyKind.Binary, result.Kind);
    }

    [Fact]
    public void Binary_display_is_base64_of_the_first_4096_bytes_only()
    {
        var big = new byte[10_000];
        Array.Fill(big, (byte)0xff);

        var result = BodyFormatter.Format(big, "application/octet-stream");

        Assert.Equal(Convert.ToBase64String(big, 0, 4096), result.Display);
        Assert.Equal(10_000, result.SizeBytes);
    }

    [Fact]
    public void Empty_body()
    {
        var result = BodyFormatter.Format([], null);

        Assert.Equal(BodyKind.Empty, result.Kind);
        Assert.Equal("", result.Display);
        Assert.Equal(0, result.SizeBytes);
    }

    [Fact]
    public void Long_text_is_cut_to_64k_characters_and_flagged()
    {
        var result = BodyFormatter.Format(new string('x', 100_000).Select(c => (byte)c).ToArray(), "text/plain");

        Assert.Equal(BodyKind.Text, result.Kind);
        Assert.Equal(BodyFormatter.TextPreviewChars, result.Display.Length);
        Assert.True(result.Truncated);
        Assert.Equal(100_000, result.SizeBytes);
    }

    [Fact]
    public void Cutting_never_splits_a_surrogate_pair()
    {
        var text = new string('x', BodyFormatter.TextPreviewChars - 1) + "\U0001F600";
        var result = BodyFormatter.Format(Encoding.UTF8.GetBytes(text), "text/plain");

        Assert.True(result.Truncated);
        Assert.False(char.IsHighSurrogate(result.Display[^1]));
    }

    [Fact]
    public void Short_text_is_not_flagged()
    {
        Assert.False(BodyFormatter.Format("hi"u8.ToArray(), "text/plain").Truncated);
    }
}
