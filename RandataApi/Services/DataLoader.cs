using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace RandataApi.Services;

/// <summary>Loads everything the API holds in memory: at startup, and after new prices were stored.</summary>
public sealed class DataLoader(
    AssetCatalog catalog, PriceCache priceCache, DocumentCache documents, HistoryDocuments historyDocuments,
    MarketOverview marketOverview, IOptions<RandataOptions> options, ILogger<DataLoader> logger)
{
    public const string OverviewDocument = "overview";

    /// <summary>
    /// Loads the catalog and the price cache, then prepares the large answers in the background.
    /// Returns false when the prices could not be read; the ones in memory then stay.
    /// </summary>
    public async Task<bool> LoadAsync()
    {
        await catalog.LoadAsync();
        if (!await priceCache.LoadAsync()) return false;
        documents.Clear();
        _ = Task.Run(PrepareDocumentsAsync);
        return true;
    }

    private async Task PrepareDocumentsAsync()
    {
        try
        {
            await documents.GetAsync(OverviewDocument, () => marketOverview.BuildAsync(), CacheItemPriority.High);
            await historyDocuments.GetDividendsAsync();
            var thisYear = UtcClock.Today.Year;
            for (var year = thisYear; year >= thisYear - options.Value.HistoryYears; year--)
                await historyDocuments.GetYearAsync(year);
            logger.LogInformation("Overview, dividends and history documents prepared.");
        }
        catch (Exception error)
        {
            // Not fatal: a document that is missing is built by the first request for it.
            logger.LogWarning("Could not prepare every large answer: {Error}", error.Message);
        }
    }
}
