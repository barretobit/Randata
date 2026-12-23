using System.Diagnostics;
using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

public sealed class JobAlreadyRunningException(string jobName)
    : Exception($"Cannot start {jobName}: another ingestion or backfill job is still running.");

public sealed record SymbolResult(string Symbol, int RowsWritten, string? Error = null);

/// <summary>
/// The jobs over every symbol. Only one runs at a time, and it stops when the app shuts down.
/// Afterwards the new prices are loaded into memory, also after a failure: some symbols may be updated.
/// </summary>
public sealed class BulkJobs(
    SymbolIngestion ingestion, YahooClient yahoo, PriceStore priceStore, DividendStore dividendStore, AssetStore assetStore,
    LogStore logStore, JobLog jobLog, DataLoader dataLoader, IHostApplicationLifetime lifetime, IOptions<RandataOptions> options,
    ILogger<BulkJobs> logger) : IDisposable
{
    /// <summary>Then Yahoo blocks the server or cannot be reached: to go on would take hours and make a block longer.</summary>
    private const int MaxFailuresInARow = 5;

    private readonly RandataOptions options = options.Value;
    private readonly CancellationToken stopping = lifetime.ApplicationStopping;
    private readonly SemaphoreSlim jobLock = new(1, 1);

    public Task<List<SymbolResult>> BackfillAllAsync() => RunAloneAsync("full backfill", async () =>
    {
        var assets = await assetStore.GetAllAsync();
        return await ForEachSymbolAsync(
            assets.Select(asset => asset.Symbol), options.BackfillPace, symbol => ingestion.BackfillAsync(symbol, stopping));
    });

    public Task<List<SymbolResult>> BackfillMissingAsync() => RunAloneAsync("missing-history backfill", async () =>
    {
        var assets = await assetStore.GetAllAsync();
        var coverage = (await priceStore.GetCoverageAsync()).ToDictionary(entry => entry.Symbol, StringComparer.OrdinalIgnoreCase);
        var windowStart = SymbolIngestion.FirstDayOfHistory(UtcClock.Today, options.HistoryYears);
        var incomplete = assets.Where(asset =>
            !HasFullHistory(asset, coverage.GetValueOrDefault(asset.Symbol), windowStart, options.HistoryGraceDays)).ToList();
        logger.LogInformation("{Incomplete} of {Total} tracked assets lack history.", incomplete.Count, assets.Count);
        return await ForEachSymbolAsync(
            incomplete.Select(asset => asset.Symbol), options.BackfillPace, symbol => ingestion.BackfillAsync(symbol, stopping));
    });

    /// <summary>Per symbol the date, null when Yahoo has none, or "ERROR: ...".</summary>
    public Task<Dictionary<string, string?>> BackfillInceptionDatesAsync() => RunAloneAsync("inception date backfill", async () =>
    {
        var results = new Dictionary<string, string?>();
        var assets = await assetStore.GetAllAsync();
        foreach (var symbol in assets.Where(asset => asset.InceptionDate is null).Select(asset => asset.Symbol))
        {
            if (results.Count > 0) await options.BackfillPace.WaitAsync(stopping);
            try
            {
                var today = UtcClock.Today;
                var details = (await yahoo.DownloadAsync(symbol, today.AddDays(-7), today, stopping)).Details;
                await assetStore.FillMissingDetailsAsync(symbol, details.Currency, details.FirstTradeDate);
                results[symbol] = details.FirstTradeDate?.ToString("yyyy-MM-dd");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                results[symbol] = "ERROR: " + error.Message;
            }
        }
        return results;
    });

    /// <summary>A start row without a summary row in api_logs means that the run died.</summary>
    public Task<List<SymbolResult>> IngestDailyAsync() => RunAloneAsync("daily ingestion", async () =>
    {
        var stopwatch = Stopwatch.StartNew();
        await jobLog.InfoAsync($"{LogStore.IngestionStarted}.");
        try
        {
            var results = await UpdateEverySymbolAsync();
            var removedRows = await DeleteOldRowsAsync();
            await jobLog.WriteAsync(Summarize(results, removedRows, stopwatch.Elapsed));
            return results;
        }
        catch (OperationCanceledException)
        {
            await jobLog.WarningAsync($"Daily ingestion stopped after {Minutes(stopwatch.Elapsed)}: the app shuts down.");
            throw;
        }
        catch (Exception error)
        {
            await jobLog.ErrorAsync($"Daily ingestion failed after {Minutes(stopwatch.Elapsed)}", error, duration: stopwatch.Elapsed);
            throw;
        }
    });

    public void Dispose() => jobLock.Dispose();

    /// <summary>Whether the history reaches back to the start of the window, or to the first trading day of a younger asset.</summary>
    public static bool HasFullHistory(Asset asset, HistoryCoverage? coverage, DateOnly windowStart, int graceDays)
    {
        if (coverage is null) return false;
        var expectedStart = asset.InceptionDate > windowStart ? asset.InceptionDate.Value : windowStart;
        return coverage.FirstDate <= expectedStart.AddDays(graceDays);
    }

    public static ApiLogEntry Summarize(IReadOnlyCollection<SymbolResult> results, int removedRows, TimeSpan duration)
    {
        var failedSymbols = results.Where(result => result.Error is not null).Select(result => result.Symbol).Order(StringComparer.Ordinal).ToList();
        var rowsWritten = results.Sum(result => result.RowsWritten);
        var failures = failedSymbols.Count > 0 ? $"{failedSymbols.Count} failed ({string.Join(", ", failedSymbols)})" : "0 failed";
        return new ApiLogEntry(
            failedSymbols.Count > 0 ? "WARNING" : "INFO",
            "ingestion",
            $"{LogStore.IngestionFinished} in {Minutes(duration)}: {results.Count} symbols, {rowsWritten} rows written, {failures}; "
            + $"{removedRows} old rows deleted.")
        {
            DurationMs = (long)duration.TotalMilliseconds,
            RowsWritten = rowsWritten,
            Success = failedSymbols.Count == 0,
        };
    }

    private async Task<List<SymbolResult>> UpdateEverySymbolAsync()
    {
        var assets = await assetStore.GetAllAsync();
        var lastDates = (await priceStore.GetCoverageAsync())
            .ToDictionary(entry => entry.Symbol, entry => entry.LastDate, StringComparer.OrdinalIgnoreCase);
        var symbolsWithoutRealClose = (await priceStore.GetSymbolsWithoutRealCloseAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var today = UtcClock.Today;

        // Also symbols that are stored but not tracked (added with /finance/admin/backfill-symbol).
        // The most outdated first, so a run after an interrupted one continues where that one stopped.
        var symbols = assets.Select(asset => asset.Symbol)
            .Union(lastDates.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(symbol => lastDates.GetValueOrDefault(symbol));
        // Once per cycle the full history is downloaded again. This fills holes and corrects old days.
        return await ForEachSymbolAsync(symbols, options.IngestionPace, symbol =>
            Rotation.IsDue(symbol, today, options.FullDownloadCycleDays) || symbolsWithoutRealClose.Contains(symbol)
                ? ingestion.BackfillAsync(symbol, stopping)
                : ingestion.UpdateAsync(symbol, stopping));
    }

    private async Task<int> DeleteOldRowsAsync()
    {
        var cutoff = SymbolIngestion.FirstDayOfHistory(UtcClock.Today, options.HistoryYears);
        return await priceStore.DeleteBarsBeforeAsync(cutoff)
            + await dividendStore.DeleteBeforeAsync(cutoff)
            + await logStore.DeleteOldAsync();
    }

    /// <summary>A symbol that fails does not stop the others. Many failures in a row do.</summary>
    private async Task<List<SymbolResult>> ForEachSymbolAsync(IEnumerable<string> symbols, Pace pace, Func<string, Task<int>> action)
    {
        var results = new List<SymbolResult>();
        var failuresInARow = 0;
        foreach (var symbol in symbols)
        {
            if (results.Count > 0) await pace.WaitAsync(stopping);
            try
            {
                results.Add(new SymbolResult(symbol, await action(symbol)));
                failuresInARow = 0;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                await jobLog.ErrorAsync($"Failed to fetch/store {symbol}", error, symbol);
                results.Add(new SymbolResult(symbol, 0, "ERROR: " + error.Message));
                // A symbol that Yahoo does not know says nothing about the others.
                if (error is YahooException { SymbolNotFound: true }) continue;
                if (++failuresInARow == MaxFailuresInARow)
                    throw new YahooException($"stopped after {MaxFailuresInARow} failures in a row, the last one: {error.Message}");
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
            if (!stopping.IsCancellationRequested) await dataLoader.LoadAsync();
            jobLock.Release();
        }
    }

    private static string Minutes(TimeSpan duration) => FormattableString.Invariant($"{duration.TotalMinutes:F1} minutes");
}
