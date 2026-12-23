using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>The tracked assets, in memory. Upper and lower case do not matter in a symbol.</summary>
public sealed class AssetCatalog(AssetStore assetStore, ILogger<AssetCatalog> logger)
{
    // Replaced as a whole on every load, so a request never sees a half-loaded catalog.
    private volatile IReadOnlyDictionary<string, CatalogEntry>? entries;

    // An empty answer would look as if nothing were tracked.
    private IReadOnlyDictionary<string, CatalogEntry> Entries =>
        entries ?? throw new DatabaseUnavailableException("The catalog is not loaded yet.");

    public IEnumerable<CatalogEntry> OfType(string assetType) => Entries.Values.Where(entry => entry.AssetType == assetType);

    public CatalogEntry? Find(string symbol) => Entries.GetValueOrDefault(symbol);

    public Dictionary<string, IEnumerable<CatalogEntry>> ByGroup() =>
        AssetTypes.Groups.ToDictionary(group => group.Value, group => OfType(group.Key));

    /// <summary>False when the database could not be read. The current catalog then stays.</summary>
    public async Task<bool> LoadAsync()
    {
        try
        {
            var assets = await assetStore.GetAllAsync();
            Load(assets);
            logger.LogInformation("Catalog loaded: {Count} assets.", assets.Count);
            return true;
        }
        catch (Exception error)
        {
            logger.LogError("Could not read the assets table: {Error}", error.Message);
            return false;
        }
    }

    public void Load(IEnumerable<Asset> assets) =>
        entries = new OrderedDictionary<string, CatalogEntry>(
            assets.Select(asset => KeyValuePair.Create(
                asset.Symbol, new CatalogEntry(asset.Symbol, asset.Name, asset.AssetType) { Properties = asset.Properties })),
            StringComparer.OrdinalIgnoreCase);
}
