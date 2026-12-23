using System.Text.Json;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>Adds and changes tracked assets. Yahoo fills in what is not given.</summary>
public sealed class AssetEditor(AssetStore assetStore, AssetCatalog catalog, YahooClient yahoo)
{
    // The lengths of the database columns. The database cuts longer texts without an error.
    public const int MaxSymbolLength = 20;
    public const int MaxNameLength = 100;

    // The properties appear next to the asset's own fields in the answers. The same name twice would break the JSON.
    private static readonly HashSet<string> ReservedPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "symbol", "name", "type", "source", "count", "date", "close", "base", "high_52w", "low_52w", "weekly",
    };

    public async Task<Asset> GetAsync(string symbol) =>
        await assetStore.GetAsync(symbol) ?? throw ApiException.NotFound(
            $"Symbol '{symbol}' is not in the assets table. Add it first via POST /finance/admin/assets.");

    public Task<YahooHistory> DownloadLastWeekAsync(string symbol, CancellationToken cancellationToken = default) =>
        yahoo.DownloadAsync(symbol, UtcClock.Today.AddDays(-7), UtcClock.Today.AddDays(1), cancellationToken);

    public async Task<Asset> AddAsync(string symbol, string? name, string? assetType, Dictionary<string, JsonElement>? properties = null)
    {
        symbol = symbol.Trim();
        properties = new Dictionary<string, JsonElement>(properties ?? []);
        CheckPropertyNames(properties);
        if (assetType is not null && !AssetTypes.Groups.ContainsKey(assetType))
            throw ApiException.Unprocessable($"Invalid asset_type '{assetType}'. Must be one of {string.Join(", ", AssetTypes.Groups.Keys)}.");
        if (await assetStore.GetAsync(symbol) is not null) throw AlreadyTracked(symbol);

        YahooSymbolDetails details;
        try
        {
            details = (await DownloadLastWeekAsync(symbol)).Details;
        }
        catch (YahooException error) when (error.SymbolNotFound)
        {
            throw ApiException.Unprocessable($"Symbol '{symbol}' was not found on Yahoo Finance.");
        }
        // As Yahoo writes it, so "aapl" is stored as "AAPL".
        symbol = details.Symbol ?? symbol;
        assetType ??= details.AssetType ?? throw ApiException.Unprocessable(
            $"Could not infer an asset category for '{symbol}'. Provide an explicit asset_type.");
        name = string.IsNullOrWhiteSpace(name) ? details.Name ?? symbol : name.Trim();
        if (name.Length > MaxNameLength) name = name[..MaxNameLength];
        if (details.Currency is not null)
            properties.TryAdd("currency", JsonSerializer.SerializeToElement(details.Currency));

        var asset = new Asset(symbol, name, assetType, properties, details.FirstTradeDate);
        if (!await assetStore.AddAsync(asset)) throw AlreadyTracked(symbol);
        await catalog.LoadAsync();
        return asset;
    }

    /// <summary>A property set to null is removed.</summary>
    public async Task<Asset> UpdateAsync(string symbol, string? name, Dictionary<string, JsonElement> propertyChanges)
    {
        name = name?.Trim();
        if (name == "") throw ApiException.Unprocessable("The name cannot be blank.");
        CheckPropertyNames(propertyChanges);
        if (name is null && propertyChanges.Count == 0)
            throw ApiException.Unprocessable("Nothing to change: send a `name` and/or `properties`.");

        var asset = await GetAsync(symbol);
        var updated = asset with { Name = name ?? asset.Name, Properties = MergeProperties(asset.Properties, propertyChanges) };
        await assetStore.UpdateAsync(updated);
        await catalog.LoadAsync();
        return updated;
    }

    public static Dictionary<string, JsonElement> MergeProperties(
        Dictionary<string, JsonElement> current, Dictionary<string, JsonElement> changes)
    {
        var merged = new Dictionary<string, JsonElement>(current);
        foreach (var (property, value) in changes)
        {
            if (value.ValueKind == JsonValueKind.Null) merged.Remove(property);
            else merged[property] = value;
        }
        return merged;
    }

    private static ApiException AlreadyTracked(string symbol) =>
        new(StatusCodes.Status409Conflict, $"Symbol '{symbol}' is already tracked.");

    private static void CheckPropertyNames(Dictionary<string, JsonElement> properties)
    {
        if (properties.Keys.FirstOrDefault(ReservedPropertyNames.Contains) is { } reserved)
            throw ApiException.Unprocessable($"A property cannot be named '{reserved}': the answers use that name for something else.");
    }
}
