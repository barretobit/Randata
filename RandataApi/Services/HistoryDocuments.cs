using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>History as one list per field: half the size of one object per day.</summary>
public sealed class HistoryDocuments(
    PriceStore priceStore, DividendStore dividendStore, DocumentCache documents, IOptions<RandataOptions> options)
{
    // Protects the memory. One year holds about 60,000 bars.
    private const int MaxRowsPerYear = 500_000;

    public Task<GzippedDocument> GetYearAsync(int year) => documents.GetAsync($"history_year:{year}", async () =>
    {
        var count = 0;
        var symbols = new Dictionary<string, BarColumns>();
        await foreach (var bar in priceStore.StreamYearAsync(year))
        {
            if (++count > MaxRowsPerYear)
                throw new ApiException(StatusCodes.Status413PayloadTooLarge, $"Year {year} exceeds the {MaxRowsPerYear:N0}-row limit.");
            if (!symbols.TryGetValue(bar.Symbol, out var columns))
                symbols[bar.Symbol] = columns = new BarColumns();
            columns.Add(bar);
        }
        return new { Year = year, Count = count, Symbols = symbols };
    }, CacheItemPriority.High);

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
        public List<double?> RealClose { get; } = [];
        public List<long?> Volume { get; } = [];

        public void Add(SymbolPriceBar bar)
        {
            Date.Add(bar.Date);
            Open.Add(bar.Open);
            High.Add(bar.High);
            Low.Add(bar.Low);
            Close.Add(bar.Close);
            RealClose.Add(bar.RealClose);
            Volume.Add(bar.Volume);
        }
    }
}
