namespace RandataApi.Services;

public sealed record OutdatedAsset(string Symbol, DateOnly? LastDate);

public sealed record DataHealthReport(
    string Status, DateOnly? NewestDate, DateTimeOffset? LoadedAt, int Assets, IReadOnlyList<OutdatedAsset> OutdatedAssets);

/// <summary>Whether the prices are up to date. Reads only the memory: that is what the API serves.</summary>
public sealed class DataHealth(AssetCatalog catalog, PriceCache priceCache)
{
    public const string Ok = "ok";
    public const string Outdated = "outdated";

    /// <summary>
    /// Cryptocurrencies trade every day, so the newest bar is at most one day old. One more day for a night that was
    /// missed and is made up for.
    /// </summary>
    private const int MaxAgeDays = 2;

    /// <summary>The longest holidays, such as the Golden Week in China, close an exchange for 9 days.</summary>
    private const int MaxAssetAgeDays = 10;

    /// <summary>A single asset can stop trading. Many at once mean that the downloads fail.</summary>
    private const double MaxOutdatedShare = 0.1;

    public DataHealthReport Check(DateOnly today)
    {
        var histories = priceCache.Histories;
        var newestDate = histories.Count > 0 ? histories.Values.Max(history => history[^1].Date) : (DateOnly?)null;
        var assets = catalog.ByGroup().Values.SelectMany(entries => entries)
            .Select(entry => new OutdatedAsset(entry.Symbol, histories.TryGetValue(entry.Symbol, out var history) ? history[^1].Date : null))
            .ToList();
        var outdatedAssets = assets.Where(asset => asset.LastDate is null || asset.LastDate < today.AddDays(-MaxAssetAgeDays)).ToList();

        var isOk = newestDate >= today.AddDays(-MaxAgeDays) && outdatedAssets.Count <= assets.Count * MaxOutdatedShare;
        return new DataHealthReport(isOk ? Ok : Outdated, newestDate, priceCache.LoadedAt, assets.Count, outdatedAssets);
    }
}
