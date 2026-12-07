using System.Text.Json;
using System.Text.Json.Serialization;
using HookRelay.Core.Entities;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace HookRelay.Infrastructure.Data;

/// <summary>Stores a header list as a JSON array of {"n":..,"v":..} objects, preserving order and repeats.</summary>
public static class HeaderListJson
{
    private sealed record Item([property: JsonPropertyName("n")] string N, [property: JsonPropertyName("v")] string V);

    public static string Serialize(List<HeaderEntry> headers) =>
        JsonSerializer.Serialize(headers.Select(h => new Item(h.Name, h.Value)));

    public static List<HeaderEntry> Deserialize(string json) =>
        (JsonSerializer.Deserialize<List<Item>>(json) ?? []).Select(i => new HeaderEntry(i.N, i.V)).ToList();

    public static ValueConverter<List<HeaderEntry>, string> Converter() => new(v => Serialize(v), v => Deserialize(v));

    public static ValueComparer<List<HeaderEntry>> Comparer() => new(
        (a, b) => ReferenceEquals(a, b) || (a != null && b != null && a.SequenceEqual(b)),
        v => v.Aggregate(0, (h, e) => HashCode.Combine(h, e)),
        v => v.ToList());
}
