using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

public sealed class SymbolIngestion(
    YahooClient yahoo, PriceStore priceStore, DividendStore dividendStore, AssetStore assetStore, JobLog jobLog,
    IOptions<RandataOptions> options, ILogger<SymbolIngestion> logger)
{
    private const double ReadjustmentTolerance = 0.001;

    public Task<int> BackfillAsync(string symbol, double retryBaseSeconds = 4) =>
        DownloadAndStoreAsync(symbol, FirstDayOfHistory(UtcClock.Today, options.Value.HistoryYears), Tomorrow, retryBaseSeconds);

    /// <summary>The end day is not included.</summary>
    public async Task<int> DownloadAndStoreAsync(string symbol, DateOnly start, DateOnly end, double retryBaseSeconds = 4)
    {
        var history = await yahoo.DownloadAsync(symbol, start, end, retryBaseSeconds);
        return await StoreAsync(symbol, history);
    }

    /// <summary>Downloads the last stored days again, for late bars and corrections.</summary>
    public async Task<int> UpdateAsync(string symbol)
    {
        if (await priceStore.GetLatestDateAsync(symbol) is not { } latestDate)
            return await BackfillAsync(symbol);

        var start = latestDate.AddDays(-options.Value.IngestionOverlapDays);
        var history = await yahoo.DownloadAsync(symbol, start, Tomorrow);
        if (WasReadjusted(await priceStore.GetBarsFromAsync(symbol, start), history.Bars))
        {
            await jobLog.InfoAsync(
                $"Yahoo re-adjusted the stored history of {symbol} (split or dividend); re-fetching the full window.", symbol);
            return await BackfillAsync(symbol);
        }
        return await StoreAsync(symbol, history);
    }

    /// <summary>Backfills start here, and the purge deletes everything before it.</summary>
    public static DateOnly FirstDayOfHistory(DateOnly today, int historyYears) => today.AddYears(-historyYears);

    /// <summary>
    /// A split or dividend moves every earlier close by the same ratio. The newest stored day is left out:
    /// its exchange may still have been open.
    /// </summary>
    public static bool WasReadjusted(IReadOnlyList<PriceBar> storedBars, IReadOnlyList<PriceBar> downloadedBars)
    {
        var downloadedCloses = downloadedBars.ToDictionary(bar => bar.Date, bar => bar.Close);
        var changes = storedBars
            .SkipLast(1)
            .Where(bar => bar.Close > 0 && downloadedCloses.GetValueOrDefault(bar.Date) > 0)
            .Select(bar => downloadedCloses[bar.Date]!.Value / bar.Close!.Value - 1)
            .ToList();
        return changes.Count >= 2 && Math.Abs(PriceValidation.Median(changes)) > ReadjustmentTolerance;
    }

    private static DateOnly Tomorrow => UtcClock.Today.AddDays(1);

    /// <summary>A spike in the newest bar only shows a night later: the stored bar is then deleted.</summary>
    private async Task<int> StoreAsync(string symbol, YahooHistory history)
    {
        foreach (var bar in history.Bars.Where(bar => !PriceValidation.IsValid(bar)))
            await jobLog.WarningAsync(
                $"Skipped invalid OHLC bar for {symbol} on {bar.Date:yyyy-MM-dd} (open {Price(bar.Open)}, high {Price(bar.High)}, "
                + $"low {Price(bar.Low)}, close {Price(bar.Close)}).", symbol);

        var bars = history.Bars.Where(PriceValidation.IsValid).ToList();
        if (bars.Count == 0) return 0;

        var barsBefore = await priceStore.GetBarsBeforeAsync(symbol, bars[0].Date, PriceValidation.RecentMovesWindow + 1);
        var barAfter = await priceStore.GetNextBarAfterAsync(symbol, bars[^1].Date);
        var spikes = PriceValidation.FindSpikes([.. barsBefore, .. bars, .. barAfter is { } next ? [next] : Array.Empty<PriceBar>()]);
        var spikeBars = bars.Where(bar => spikes.Contains(bar.Date)).ToList();
        foreach (var bar in spikeBars)
            await jobLog.WarningAsync(
                $"Skipped price spike for {symbol} on {bar.Date:yyyy-MM-dd}: close {bar.Close} jumps away from its neighbours and straight back.",
                symbol);

        var goodBars = bars.Except(spikeBars).ToList();
        await priceStore.SaveBarsAsync(symbol, goodBars);
        await StoreDetailsAsync(symbol, history);

        var removed = await priceStore.DeleteBarsAsync(symbol, spikeBars.ConvertAll(bar => bar.Date));
        if (removed > 0)
            await jobLog.WarningAsync($"Removed {removed} previously stored price spike(s) for {symbol}.", symbol);
        logger.LogInformation("Stored {Count} bars for {Symbol} ({First:yyyy-MM-dd}..{Last:yyyy-MM-dd}).",
            goodBars.Count, symbol, bars[0].Date, bars[^1].Date);
        return goodBars.Count;
    }

    /// <summary>A failure here never stops the prices.</summary>
    private async Task StoreDetailsAsync(string symbol, YahooHistory history)
    {
        try
        {
            await dividendStore.SaveAsync(history.Dividends);
            if (history.Details.Currency is { } currency)
                await assetStore.SetCurrencyIfMissingAsync(symbol, currency);
        }
        catch (Exception error)
        {
            await jobLog.WarningAsync($"Could not store the dividends or currency of {symbol}: {error.Message}", symbol);
        }
    }

    private static string Price(double? price) => price?.ToString() ?? "missing";
}
