using System.Text.Json;
using System.Text.Json.Serialization;

namespace RandataApi.Models;

public sealed record Asset(
    string Symbol,
    string Name,
    string AssetType,
    Dictionary<string, JsonElement> Properties,
    DateOnly? InceptionDate);

public sealed record CatalogEntry(string Symbol, string Name, [property: JsonIgnore] string AssetType)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Properties { get; init; } = [];

    public string? Property(string name) =>
        Properties.TryGetValue(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : null;
}

public static class AssetTypes
{
    public const string Fx = "fx";
    public const string Index = "index";
    public const string Metal = "metal";
    public const string Stock = "stock";
    public const string Etf = "etf";
    public const string Crypto = "crypto";

    public static readonly IReadOnlyDictionary<string, string> Groups = new Dictionary<string, string>
    {
        [Fx] = "fx_pairs",
        [Index] = "indexes",
        [Metal] = "precious_metals",
        [Stock] = "stocks",
        [Etf] = "etfs",
        [Crypto] = "crypto",
    };
}
