using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

/// <summary>The jobs over every symbol.</summary>
[ApiController]
[RequireAdminKey]
[Route("finance/admin")]
public sealed class AdminJobsController(BulkJobs bulkJobs, AssetStore assetStore, PriceStore priceStore) : ControllerBase
{
    /// <summary>Download all histories</summary>
    /// <remarks>Takes many minutes.</remarks>
    [HttpPost("backfill")]
    public Task<object> BackfillAll() => RunJobAsync(bulkJobs.BackfillAllAsync);

    /// <summary>Download missing histories</summary>
    /// <remarks>Takes many minutes.</remarks>
    [HttpPost("backfill-missing")]
    public Task<object> BackfillMissing() => RunJobAsync(bulkJobs.BackfillMissingAsync);

    /// <summary>Run nightly ingestion</summary>
    [HttpPost("ingest-daily")]
    public Task<object> IngestDaily() => RunJobAsync(bulkJobs.IngestDailyAsync);

    /// <summary>Download inception dates</summary>
    [HttpPost("assets/backfill-inception-dates")]
    public async Task<object> BackfillInceptionDates()
    {
        var results = await bulkJobs.BackfillInceptionDatesAsync();
        return new
        {
            Status = "done",
            FetchedAt = DateTimeOffset.UtcNow,
            Results = results.Select(result => new { Symbol = result.Key, InceptionDate = result.Value }),
        };
    }

    private async Task<object> RunJobAsync(Func<Task<List<SymbolResult>>> job)
    {
        var resultBySymbol = (await job()).ToDictionary(result => result.Symbol, StringComparer.OrdinalIgnoreCase);

        // Every tracked asset, then the symbols the job updated that are stored without being tracked.
        var assets = (await assetStore.GetAllAsync()).ToDictionary(asset => asset.Symbol, StringComparer.OrdinalIgnoreCase);
        var symbols = assets.Keys.Union(resultBySymbol.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var latestBars = await priceStore.GetLatestBarsAsync(symbols);
        return new
        {
            Status = "done",
            FetchedAt = DateTimeOffset.UtcNow,
            Results = symbols.Select(symbol =>
            {
                var asset = assets.GetValueOrDefault(symbol);
                var result = resultBySymbol.GetValueOrDefault(symbol);
                return new
                {
                    Symbol = symbol,
                    asset?.Name,
                    asset?.AssetType,
                    RowsWritten = result?.Error ?? (object?)result?.RowsWritten,
                    Latest = latestBars.TryGetValue(symbol, out var bar) ? bar : (PriceBar?)null,
                };
            }),
        };
    }
}
