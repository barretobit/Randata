using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>Downloads, checks and stores the prices of one symbol.</summary>
public sealed class SymbolIngestion(
    YahooClient yahoo, PriceStore priceStore, DividendStore dividendStore, AssetStore assetStore, JobLog jobLog,
    IOptions<RandataOptions> options, ILogger<SymbolIngestion> logger)
{
    /// <summary>Far below the smallest dividends (0.005%), far above the rounding of the prices.</summary>
    private const double ReadjustmentTolerance = 0.00001;

    /// <summary>More than this looks like an incomplete answer of Yahoo.</summary>
    private const double MaxOutdatedShare = 0.01;

    /// <summary>
    /// Kept in addition to HistoryYears. The change over 10 years starts from the last close on or before that day,
    /// which can be a weekend or a holiday.
    /// </summary>
    private const int ExtraHistoryDays = 14;

    private const int MaxBarsInLogRow = 10;

    /// <summary>Downloads the full history.</summary>
    public async Task<int> BackfillAsync(string symbol, CancellationToken cancellationToken = default)
    {
        var start = FirstDayOfHistory(UtcClock.Today, options.Value.HistoryYears);
        return await StoreAsync(symbol, await yahoo.DownloadAsync(symbol, start, Tomorrow, cancellationToken));
    }

    /// <summary>Downloads the new days, and the last stored ones again for late bars and corrections.</summary>
    public async Task<int> UpdateAsync(string symbol, CancellationToken cancellationToken = default)
    {
        if (await priceStore.GetLatestDateAsync(symbol) is not { } latestDate)
            return await BackfillAsync(symbol, cancellationToken);

        var start = latestDate.AddDays(-options.Value.IngestionOverlapDays);
        var history = await yahoo.DownloadAsync(symbol, start, Tomorrow, cancellationToken);
        if (WasReadjusted(await priceStore.GetHistoryAsync(symbol, start), history.Bars))
        {
            await jobLog.InfoAsync(
                $"Yahoo re-adjusted the stored history of {symbol} (split or dividend); re-fetching the full window.", symbol);
            return await BackfillAsync(symbol, cancellationToken);
        }
        return await StoreAsync(symbol, history);
    }

    /// <summary>Backfills start here, and the purge deletes everything before it.</summary>
    public static DateOnly FirstDayOfHistory(DateOnly today, int historyYears) => today.AddYears(-historyYears).AddDays(-ExtraHistoryDays);

    /// <summary>
    /// A split or dividend moves every earlier close by the same ratio, so the oldest days show it, even when Yahoo
    /// sends it some days late. The newest stored day is left out: its exchange may still have been open.
    /// </summary>
    public static bool WasReadjusted(IReadOnlyList<PriceBar> storedBars, IReadOnlyList<PriceBar> downloadedBars)
    {
        var downloadedCloses = downloadedBars.ToDictionary(bar => bar.Date, bar => bar.Close);
        var changes = storedBars
            .SkipLast(1)
            .Where(bar => bar.Close > 0 && downloadedCloses.GetValueOrDefault(bar.Date) > 0)
            .Select(bar => downloadedCloses[bar.Date]!.Value / bar.Close!.Value - 1)
            .Take(3)
            .ToList();
        return changes.Count >= 2 && Math.Abs(PriceValidation.Median(changes)) > ReadjustmentTolerance;
    }

    private static DateOnly Tomorrow => UtcClock.Today.AddDays(1);

    private async Task<int> StoreAsync(string symbol, YahooHistory history)
    {
        var barsWithClose = history.Bars.Where(bar => bar.Close is not null).ToList();
        var bars = barsWithClose.Where(PriceValidation.IsValid).ToList();
        await LogSkippedAsync(symbol, "invalid bar(s)", barsWithClose.Where(bar => !PriceValidation.IsValid(bar)).ToList());
        if (bars.Count == 0) return 0;

        var barsBefore = await priceStore.GetBarsBeforeAsync(symbol, bars[0].Date, PriceValidation.RecentMovesWindow + 1);
        var barAfter = await priceStore.GetNextBarAfterAsync(symbol, bars[^1].Date);
        var spikes = PriceValidation.FindSpikes([.. barsBefore, .. bars, .. barAfter is { } next ? [next] : Array.Empty<PriceBar>()]);
        await LogSkippedAsync(symbol, "price spike(s)", bars.Where(bar => spikes.Contains(bar.Date)).ToList());

        var goodBars = bars.Where(bar => !spikes.Contains(bar.Date)).ToList();
        await priceStore.SaveBarsAsync(symbol, goodBars);
        await DeleteOutdatedBarsAsync(symbol, history.Bars, goodBars);
        await StoreDetailsAsync(symbol, history);

        logger.LogInformation("Stored {Count} bars for {Symbol} ({First:yyyy-MM-dd}..{Last:yyyy-MM-dd}).",
            goodBars.Count, symbol, bars[0].Date, bars[^1].Date);
        return goodBars.Count;
    }

    /// <summary>
    /// Deletes stored bars that Yahoo does not confirm any more: a newest bar that turned out to be a spike, or the
    /// first trades of a week, which have the date of Sunday until Yahoo adds them to Monday. Nothing would correct
    /// or adjust them again.
    /// </summary>
    private async Task DeleteOutdatedBarsAsync(string symbol, List<PriceBar> downloadedBars, List<PriceBar> goodBars)
    {
        var confirmedDays = goodBars.Concat(downloadedBars.Where(bar => bar.Close is null)).Select(bar => bar.Date).ToHashSet();
        var storedBars = await priceStore.GetHistoryAsync(symbol, downloadedBars[0].Date, downloadedBars[^1].Date);
        var outdatedDays = storedBars.Select(bar => bar.Date).Where(day => !confirmedDays.Contains(day)).ToList();
        if (outdatedDays.Count == 0) return;

        var days = string.Join(", ", outdatedDays.TakeLast(MaxBarsInLogRow).Select(day => day.ToString("yyyy-MM-dd")));
        if (outdatedDays.Count > Math.Max(2, downloadedBars.Count * MaxOutdatedShare))
        {
            await jobLog.WarningAsync(
                $"Yahoo did not confirm {outdatedDays.Count} stored bars of {symbol}. That is too many, so they were kept. The last ones: {days}.", symbol);
            return;
        }
        await priceStore.DeleteBarsAsync(symbol, outdatedDays);
        await jobLog.InfoAsync($"Deleted {outdatedDays.Count} stored bar(s) of {symbol} that Yahoo no longer confirms: {days}.", symbol);
    }

    /// <summary>One row per symbol, so old errors of Yahoo do not bury the rest of the logs.</summary>
    private async Task LogSkippedAsync(string symbol, string what, List<PriceBar> bars)
    {
        if (bars.Count == 0) return;
        var newest = bars.TakeLast(MaxBarsInLogRow).Reverse().Select(bar => FormattableString.Invariant(
            $"{bar.Date:yyyy-MM-dd} (open {bar.Open:G6}, high {bar.High:G6}, low {bar.Low:G6}, close {bar.Close:G6})"));
        var others = bars.Count > MaxBarsInLogRow ? $" and {bars.Count - MaxBarsInLogRow} older" : "";
        await jobLog.WarningAsync($"Skipped {bars.Count} {what} for {symbol}: {string.Join(", ", newest)}{others}.", symbol);
    }

    /// <summary>A failure here never stops the prices.</summary>
    private async Task StoreDetailsAsync(string symbol, YahooHistory history)
    {
        try
        {
            await dividendStore.SaveAsync(history.Dividends);
            await assetStore.FillMissingDetailsAsync(symbol, history.Details.Currency, history.Details.FirstTradeDate);
        }
        catch (Exception error)
        {
            await jobLog.WarningAsync($"Could not store the dividends or details of {symbol}: {error.Message}", symbol);
        }
    }
}
