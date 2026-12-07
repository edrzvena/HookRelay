using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HookRelay.Web.Formatting;

public enum BodyKind { Empty, Json, Text, Binary }

/// <param name="Display">Plain text for the view to HTML-encode; for <see cref="BodyKind.Binary"/> the base64 of the first <see cref="BodyFormatter.BinaryPreviewBytes"/> bytes.</param>
/// <param name="SizeBytes">Size of the whole body.</param>
/// <param name="Truncated">Text kinds: <paramref name="Display"/> was cut to <see cref="BodyFormatter.TextPreviewChars"/> characters. Binary: only the first <see cref="BodyFormatter.BinaryPreviewBytes"/> bytes are shown.</param>
public sealed record FormattedBody(BodyKind Kind, string Display, int SizeBytes, bool Truncated = false);

public static class BodyFormatter
{
    public const int BinaryPreviewBytes = 4096;

    /// <summary>Text and JSON shown on the page are cut to this many characters (about 64 KB).</summary>
    public const int TextPreviewChars = 64 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        // The view HTML-encodes; escaping here as well would only distort what the sender actually sent.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static FormattedBody Format(byte[] body, string? contentType)
    {
        if (body.Length == 0) return new FormattedBody(BodyKind.Empty, string.Empty, 0);

        var mediaType = ParseMediaType(contentType);
        var isJson = mediaType is "application/json" || (mediaType?.EndsWith("+json", StringComparison.Ordinal) ?? false);

        if (isJson && TryPrettyPrint(body, out var json)) return Text(BodyKind.Json, json, body.Length);

        if ((isJson || IsTextLike(mediaType)) && TryDecodeText(body, out var text))
            return Text(BodyKind.Text, text, body.Length);

        var preview = Convert.ToBase64String(body, 0, Math.Min(body.Length, BinaryPreviewBytes));
        return new FormattedBody(BodyKind.Binary, preview, body.Length, body.Length > BinaryPreviewBytes);
    }

    private static FormattedBody Text(BodyKind kind, string text, int size)
    {
        if (text.Length <= TextPreviewChars) return new FormattedBody(kind, text, size);
        var cut = TextPreviewChars;
        if (char.IsHighSurrogate(text[cut - 1])) cut--;   // never split a surrogate pair
        return new FormattedBody(kind, text[..cut], size, Truncated: true);
    }

    private static string? ParseMediaType(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var parsed) ? parsed.MediaType?.ToLowerInvariant() : null;

    private static bool IsTextLike(string? mediaType) =>
        mediaType is null
        || mediaType.StartsWith("text/", StringComparison.Ordinal)
        || mediaType is "application/x-www-form-urlencoded" or "application/xml"
        || mediaType.EndsWith("+xml", StringComparison.Ordinal);

    private static bool TryPrettyPrint(byte[] body, out string pretty)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            pretty = JsonSerializer.Serialize(doc.RootElement, Pretty);
            return true;
        }
        catch (JsonException)
        {
            pretty = string.Empty;
            return false;
        }
    }

    private static bool TryDecodeText(byte[] body, out string text)
    {
        try
        {
            text = StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
        // A NUL byte is never legitimate text; treat it as binary.
        return !text.Contains('\0');
    }
}
