using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>
/// The tracked assets, held in memory. Loaded at startup and again whenever an asset or the price
/// cache changes, so a new asset shows up in the public endpoints without a restart.
/// </summary>
public sealed class AssetCatalog(AssetStore assetStore, ILogger<AssetCatalog> logger)
{
    // Replaced as a whole on every load, so a request never sees a half-loaded catalog.
    private volatile IReadOnlyList<CatalogEntry> entries = [];

    /// <summary>Every tracked asset, in the order they were added.</summary>
    public IReadOnlyList<CatalogEntry> Entries => entries;

    public IEnumerable<CatalogEntry> OfType(string assetType) => entries.Where(entry => entry.AssetType == assetType);

    /// <summary>The asset with exactly this symbol, or null.</summary>
    public CatalogEntry? Find(string symbol) => entries.FirstOrDefault(entry => entry.Symbol == symbol);

    /// <summary>Every tracked asset by group: fx_pairs, indexes, precious_metals, stocks, etfs, crypto.</summary>
    public Dictionary<string, IEnumerable<CatalogEntry>> ByGroup() =>
        AssetTypes.Groups.ToDictionary(group => group.Value, group => OfType(group.Key));

    /// <summary>Reads the assets table again. On failure the current catalog stays.</summary>
    public async Task LoadAsync()
    {
        try
        {
            Load(await assetStore.GetAllAsync());
            logger.LogInformation("Catalog loaded: {Count} assets.", entries.Count);
        }
        catch (Exception error)
        {
            logger.LogError("Could not read the assets table: {Error}", error.Message);
        }
    }

    public void Load(IEnumerable<Asset> assets) =>
        entries = assets
            .Select(asset => new CatalogEntry(asset.Symbol, asset.Name, asset.AssetType) { Properties = asset.Properties })
            .ToList();
}
