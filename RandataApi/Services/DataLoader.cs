using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace RandataApi.Services;

/// <summary>Loads the catalog and the prices into memory: at startup, after every download, and again after a failure.</summary>
public sealed class DataLoader(
    AssetCatalog catalog, PriceCache priceCache, DocumentCache documents, HistoryDocuments historyDocuments,
    MarketOverview marketOverview, IOptions<RandataOptions> options, ILogger<DataLoader> logger) : BackgroundService
{
    public const string OverviewDocument = "overview";

    private static readonly TimeSpan PauseAfterFailure = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim loadLock = new(1, 1);

    private volatile bool lastLoadFailed;

    /// <summary>False when the database could not be read. What is in memory then stays, and the load is tried again soon.</summary>
    public async Task<bool> LoadAsync()
    {
        await loadLock.WaitAsync();
        try
        {
            lastLoadFailed = !(await catalog.LoadAsync() && await priceCache.LoadAsync());
            if (lastLoadFailed) return false;
            documents.Clear();
        }
        finally
        {
            loadLock.Release();
        }
        _ = Task.Run(PrepareDocumentsAsync);
        return true;
    }

    public override void Dispose()
    {
        loadLock.Dispose();
        base.Dispose();
    }

    /// <summary>Without this, a database that is away for a moment would leave the API empty or outdated until the next night.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            await Task.Delay(PauseAfterFailure, stoppingToken);
            if (lastLoadFailed) await LoadAsync();
        }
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
