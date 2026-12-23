using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>
/// The large history answers in column format: one list per field instead of one object per day, about
/// half the size. Prepared after every load of the price cache, so requests do not wait on the database.
/// </summary>
public sealed class HistoryDocuments(
    PriceStore priceStore, DividendStore dividendStore, DocumentCache documents, IOptions<RandataOptions> options)
{
    // One year holds about 60,000 bars. This only protects the memory should the catalog grow without limit.
    private const int MaxRowsPerYear = 500_000;

    /// <summary>Every bar of one calendar year, by symbol.</summary>
    public Task<GzippedDocument> GetYearAsync(int year) => documents.GetAsync($"history_year:{year}", async () =>
    {
        var bars = await priceStore.GetBarsBetweenAsync(new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), MaxRowsPerYear + 1);
        if (bars.Count > MaxRowsPerYear)
            throw new ApiException(StatusCodes.Status413PayloadTooLarge, $"Year {year} exceeds the {MaxRowsPerYear:N0}-row limit.");

        var symbols = new Dictionary<string, BarColumns>();
        foreach (var bar in bars)
        {
            if (!symbols.TryGetValue(bar.Symbol, out var columns))
                symbols[bar.Symbol] = columns = new BarColumns();
            columns.Add(bar);
        }
        return new { Year = year, bars.Count, Symbols = symbols };
    }, CacheItemPriority.High);

    /// <summary>Every dividend of the history window, by symbol.</summary>
    public Task<GzippedDocument> GetDividendsAsync() => documents.GetAsync("dividends", async () =>
    {
        var firstYear = UtcClock.Today.Year - options.Value.HistoryYears;
        var dividends = await dividendStore.GetSinceAsync(new DateOnly(firstYear, 1, 1));
        var symbols = dividends.GroupBy(dividend => dividend.Symbol).ToDictionary(
            group => group.Key,
            group => new { Date = group.Select(dividend => dividend.Date), Amount = group.Select(dividend => dividend.Amount) });
        return new { dividends.Count, Symbols = symbols };
    }, CacheItemPriority.High);

    private sealed class BarColumns
    {
        public List<DateOnly> Date { get; } = [];
        public List<double?> Open { get; } = [];
        public List<double?> High { get; } = [];
        public List<double?> Low { get; } = [];
        public List<double?> Close { get; } = [];
        public List<long?> Volume { get; } = [];

        public void Add(SymbolPriceBar bar)
        {
            Date.Add(bar.Date);
            Open.Add(bar.Open);
            High.Add(bar.High);
            Low.Add(bar.Low);
            Close.Add(bar.Close);
            Volume.Add(bar.Volume);
        }
    }
}
