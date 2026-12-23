using System.Diagnostics;
using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>A job was started while another one is still running.</summary>
public sealed class JobAlreadyRunningException(string jobName)
    : Exception($"Cannot start {jobName}: another ingestion or backfill job is still running.");

/// <summary>What a job did for one symbol: the number of stored bars, or the error that stopped it.</summary>
public sealed record SymbolResult(string Symbol, int RowsWritten, string? Error = null);

/// <summary>The jobs that work through every symbol. Only one of them runs at a time.</summary>
public sealed class BulkJobs(
    SymbolIngestion ingestion, HistoryAudit audit, YahooClient yahoo, PriceStore priceStore, DividendStore dividendStore,
    AssetStore assetStore, LogStore logStore, JobLog jobLog, IOptions<RandataOptions> options, ILogger<BulkJobs> logger) : IDisposable
{
    private readonly RandataOptions options = options.Value;
    private readonly SemaphoreSlim jobLock = new(1, 1);

    /// <summary>Downloads the full history of every tracked asset.</summary>
    public Task<List<SymbolResult>> BackfillAllAsync() => RunAloneAsync("full backfill", async () =>
    {
        var assets = await assetStore.GetAllAsync();
        return await ForEachSymbolAsync(assets.Select(asset => asset.Symbol), options.BackfillPace,
            symbol => ingestion.BackfillAsync(symbol, options.BackfillPace.RetryBaseSeconds));
    });

    /// <summary>Downloads the full history of the tracked assets whose stored history starts too late. Slow on purpose.</summary>
    public Task<List<SymbolResult>> BackfillMissingAsync() => RunAloneAsync("missing-history backfill", async () =>
    {
        var assets = await assetStore.GetAllAsync();
        var coverage = (await priceStore.GetCoverageAsync()).ToDictionary(entry => entry.Symbol);
        var windowStart = SymbolIngestion.FirstDayOfHistory(UtcClock.Today, options.HistoryYears);
        var incomplete = assets.Where(asset =>
            !HasFullHistory(asset, coverage.GetValueOrDefault(asset.Symbol), windowStart, options.HistoryGraceDays)).ToList();
        logger.LogInformation("{Incomplete} of {Total} tracked assets lack history.", incomplete.Count, assets.Count);
        return await ForEachSymbolAsync(incomplete.Select(asset => asset.Symbol), options.SlowBackfillPace,
            symbol => ingestion.BackfillAsync(symbol, options.SlowBackfillPace.RetryBaseSeconds));
    });

    /// <summary>
    /// Stores the first trading day of every asset that has none yet. It tells a young asset apart from one with
    /// missing history. The answer holds the date, null when Yahoo has none, or "ERROR: ..." per symbol.
    /// </summary>
    public Task<Dictionary<string, string?>> BackfillInceptionDatesAsync() => RunAloneAsync("inception date backfill", async () =>
    {
        var results = new Dictionary<string, string?>();
        var assets = await assetStore.GetAllAsync();
        foreach (var symbol in assets.Where(asset => asset.InceptionDate is null).Select(asset => asset.Symbol))
        {
            if (results.Count > 0) await options.SlowBackfillPace.WaitAsync();
            try
            {
                var today = UtcClock.Today;
                var history = await yahoo.DownloadAsync(symbol, today.AddDays(-7), today, options.SlowBackfillPace.RetryBaseSeconds);
                if (history.Details.FirstTradeDate is { } inceptionDate)
                    await assetStore.SetInceptionDateIfMissingAsync(symbol, inceptionDate);
                results[symbol] = history.Details.FirstTradeDate?.ToString("yyyy-MM-dd");
            }
            catch (Exception error)
            {
                results[symbol] = "ERROR: " + error.Message;
            }
        }
        return results;
    });

    /// <summary>
    /// The nightly ingestion: new bars for every symbol, holes filled, then the audit of the stored history.
    /// Writes a start row and a summary row to api_logs, so a start without a summary means that the run died.
    /// </summary>
    public Task<List<SymbolResult>> IngestDailyAsync() => RunAloneAsync("daily ingestion", async () =>
    {
        var stopwatch = Stopwatch.StartNew();
        await jobLog.InfoAsync("Daily ingestion started.");
        try
        {
            var results = await UpdateEverySymbolAsync();
            var auditResult = await audit.RunAsync((await priceStore.GetCoverageAsync()).Select(entry => entry.Symbol));
            await jobLog.WriteAsync(Summarize(results, auditResult, stopwatch.Elapsed));
            await logStore.DeleteOldAsync();
            return results;
        }
        catch (Exception error)
        {
            await jobLog.ErrorAsync($"Daily ingestion failed after {Minutes(stopwatch.Elapsed)}", error, duration: stopwatch.Elapsed);
            throw;
        }
    });

    /// <summary>Deletes prices and dividends older than HistoryYears.</summary>
    public Task PurgeOldHistoryAsync() => RunAloneAsync("history purge", async () =>
    {
        var cutoff = SymbolIngestion.FirstDayOfHistory(UtcClock.Today, options.HistoryYears);
        var removedBars = await priceStore.DeleteBarsBeforeAsync(cutoff);
        await jobLog.InfoAsync($"History purge deleted {removedBars} price bars dated before {cutoff:yyyy-MM-dd}.");
        var removedDividends = await dividendStore.DeleteBeforeAsync(cutoff);
        await jobLog.InfoAsync($"History purge deleted {removedDividends} dividends dated before {cutoff:yyyy-MM-dd}.");
        return removedBars + removedDividends;
    });

    public void Dispose() => jobLock.Dispose();

    /// <summary>
    /// Whether the stored history reaches back to the start of the window, or to the first trading day of an asset
    /// that is younger. Some days are allowed for weekends and holidays.
    /// </summary>
    public static bool HasFullHistory(Asset asset, HistoryCoverage? coverage, DateOnly windowStart, int graceDays)
    {
        if (coverage is null) return false;
        var expectedStart = asset.InceptionDate > windowStart ? asset.InceptionDate.Value : windowStart;
        return coverage.FirstDate <= expectedStart.AddDays(graceDays);
    }

    public static ApiLogEntry Summarize(IReadOnlyCollection<SymbolResult> results, AuditResult audit, TimeSpan duration)
    {
        var failedSymbols = results.Where(result => result.Error is not null).Select(result => result.Symbol).Order(StringComparer.Ordinal).ToList();
        var rowsWritten = results.Sum(result => result.RowsWritten);
        var failures = failedSymbols.Count > 0 ? $"{failedSymbols.Count} failed ({string.Join(", ", failedSymbols)})" : "0 failed";
        return new ApiLogEntry(
            failedSymbols.Count > 0 ? "WARNING" : "INFO",
            "ingestion",
            $"Daily ingestion finished in {Minutes(duration)}: {results.Count} symbols, {rowsWritten} rows written, {failures}; "
            + $"history audit repaired {audit.Repaired}, {audit.Unresolved} unresolved, {audit.Deferred} deferred.")
        {
            DurationMs = (long)duration.TotalMilliseconds,
            RowsWritten = rowsWritten,
            Success = failedSymbols.Count == 0,
        };
    }

    private async Task<List<SymbolResult>> UpdateEverySymbolAsync()
    {
        var assets = await assetStore.GetAllAsync();
        var coverage = await priceStore.GetCoverageAsync();
        var gaps = (await priceStore.GetHistoryGapsAsync(options.MarketGapDays)).ToLookup(gap => gap.Symbol);
        var today = UtcClock.Today;

        // Also symbols that are stored but not tracked (added with /finance/admin/backfill-symbol).
        var symbols = assets.Select(asset => asset.Symbol).Union(coverage.Select(entry => entry.Symbol));
        return await ForEachSymbolAsync(symbols, options.IngestionPace, async symbol =>
        {
            // Once per cycle the full history is downloaded again, to pick up corrections of old days.
            if (Rotation.IsDue(symbol, today, options.AuditCycleDays)) return await ingestion.BackfillAsync(symbol);

            var rowsWritten = 0;
            foreach (var gap in gaps[symbol])
                rowsWritten += await ingestion.DownloadAndStoreAsync(symbol, gap.Start, gap.End);
            return rowsWritten + await ingestion.UpdateAsync(symbol);
        });
    }

    /// <summary>Does the same for every symbol, with a pause in between. A symbol that fails does not stop the others.</summary>
    private async Task<List<SymbolResult>> ForEachSymbolAsync(IEnumerable<string> symbols, Pace pace, Func<string, Task<int>> action)
    {
        var results = new List<SymbolResult>();
        foreach (var symbol in symbols)
        {
            if (results.Count > 0) await pace.WaitAsync();
            try
            {
                results.Add(new SymbolResult(symbol, await action(symbol)));
            }
            catch (Exception error)
            {
                await jobLog.ErrorAsync($"Failed to fetch/store {symbol}", error, symbol);
                results.Add(new SymbolResult(symbol, 0, "ERROR: " + error.Message));
            }
        }
        return results;
    }

    // This guards one process, which is all the API runs in.
    private async Task<T> RunAloneAsync<T>(string jobName, Func<Task<T>> job)
    {
        if (!await jobLock.WaitAsync(TimeSpan.Zero)) throw new JobAlreadyRunningException(jobName);
        try
        {
            return await job();
        }
        finally
        {
            jobLock.Release();
        }
    }

    private static string Minutes(TimeSpan duration) => FormattableString.Invariant($"{duration.TotalMinutes:F1} minutes");
}
