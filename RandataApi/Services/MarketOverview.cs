using System.Text.Json;
using System.Text.Json.Serialization;
using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

public sealed record OverviewAsset
{
    public required string Symbol { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public DateOnly Date { get; init; }
    public double Close { get; init; }

    /// <summary>Change over a horizon = close / base - 1.</summary>
    public required Dictionary<string, double?> Base { get; init; }

    [JsonPropertyName("high_52w")]
    public double? High52Weeks { get; init; }

    [JsonPropertyName("low_52w")]
    public double? Low52Weeks { get; init; }

    public required List<double> Weekly { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> Properties { get; init; } = [];
}

/// <summary>Horizons count back from the newest bar, not from today, so a late ingestion never shortens them.</summary>
public sealed class MarketOverview(AssetCatalog catalog, PriceCache priceCache, PriceStore priceStore)
{
    /// <summary>How far back to look for a close: enough for weekends and long holidays.</summary>
    private const int BaseSearchDays = 10;

    private const int MaxBaseRows = 50_000;

    private static readonly string[] Horizons = ["1d", "1w", "1m", "3m", "6m", "ytd", "1y", "3y", "5y", "10y"];

    /// <summary>When the database is down: fails, or leaves out the long horizons if it is not required.</summary>
    public async Task<object> BuildAsync(bool requireDatabase = true)
    {
        var histories = priceCache.Histories;
        var newestDay = histories.Count > 0 ? histories.Values.Max(history => history[^1].Date) : UtcClock.Today;
        var starts = HorizonStarts(newestDay);

        var oldestCachedStart = priceCache.WindowStart.AddDays(BaseSearchDays);
        var databaseBases = await ReadLongHorizonsAsync(starts.Where(entry => entry.Value < oldestCachedStart), requireDatabase);

        var assets = catalog.ByGroup().Values
            .SelectMany(entries => entries)
            .Where(entry => histories.TryGetValue(entry.Symbol, out var history) && history[^1].Close is not null)
            .Select(entry => Describe(entry, histories[entry.Symbol]))
            .ToList();
        return new
        {
            AsOf = assets.Count > 0 ? assets.Max(asset => asset.Date) : (DateOnly?)null,
            priceCache.LoadedAt,
            Starts = starts,
            assets.Count,
            Assets = assets,
        };

        OverviewAsset Describe(CatalogEntry entry, List<PriceBar> history)
        {
            var lastYear = history.Where(bar => bar.Date >= newestDay.AddDays(-365)).ToList();
            return new OverviewAsset
            {
                Symbol = entry.Symbol,
                Name = entry.Name,
                Type = entry.AssetType,
                Date = history[^1].Date,
                Close = history[^1].Close!.Value,
                Base = Horizons.ToDictionary(horizon => horizon, horizon => Round(BaseOf(horizon, entry.Symbol, history))),
                High52Weeks = Round(lastYear.Max(bar => AsTraded(bar, bar.High))),
                Low52Weeks = Round(lastYear.Min(bar => AsTraded(bar, bar.Low))),
                Weekly = WeeklyCloses(history, newestDay).ConvertAll(close => Round(close)!.Value),
                Properties = entry.Properties,
            };
        }

        double? BaseOf(string horizon, string symbol, List<PriceBar> history)
        {
            if (horizon == "1d") return history.Count > 1 ? history[^2].Close : null;
            if (starts[horizon] >= oldestCachedStart) return CloseOnOrBefore(history, starts[horizon]);
            return databaseBases.TryGetValue(horizon, out var bases) && bases.TryGetValue(symbol, out var close) ? close : null;
        }
    }

    public static Dictionary<string, DateOnly> HorizonStarts(DateOnly today) => new()
    {
        ["1w"] = today.AddDays(-7),
        ["1m"] = today.AddDays(-30),
        ["3m"] = today.AddDays(-91),
        ["6m"] = today.AddDays(-182),
        ["1y"] = today.AddDays(-365),
        ["3y"] = today.AddDays(-1096),
        ["5y"] = today.AddDays(-1826),
        ["10y"] = today.AddDays(-3652),
        ["ytd"] = new DateOnly(today.Year - 1, 12, 31),
    };

    public static double? CloseOnOrBefore(List<PriceBar> history, DateOnly day)
    {
        var index = history.FindLastIndex(bar => bar.Date <= day);
        return index >= 0 && history[index].Date >= day.AddDays(-BaseSearchDays) ? history[index].Close : null;
    }

    public static List<double> WeeklyCloses(List<PriceBar> history, DateOnly today) =>
        history
            .Where(bar => bar.Date >= today.AddDays(-52 * 7) && bar.Close is not null)
            .GroupBy(bar => MondayOf(bar.Date))
            .Select(week => week.Last().Close!.Value)
            .ToList();

    /// <summary>By horizon and symbol, for the horizons that start before the prices in memory.</summary>
    private async Task<Dictionary<string, Dictionary<string, double>>> ReadLongHorizonsAsync(
        IEnumerable<KeyValuePair<string, DateOnly>> starts, bool requireDatabase)
    {
        var bases = new Dictionary<string, Dictionary<string, double>>();
        try
        {
            foreach (var (horizon, start) in starts)
                bases[horizon] = await ReadBasesAsync(start);
        }
        catch (DatabaseUnavailableException) when (!requireDatabase)
        {
            // The overview is sent without the horizons that are missing.
        }
        return bases;
    }

    private async Task<Dictionary<string, double>> ReadBasesAsync(DateOnly start)
    {
        var bases = new Dictionary<string, double>();
        // Sorted by symbol then date, so the latest close of each symbol wins.
        foreach (var bar in await priceStore.GetBarsBetweenAsync(start.AddDays(-BaseSearchDays), start, MaxBaseRows))
            if (bar.Close is { } close)
                bases[bar.Symbol] = close;
        return bases;
    }

    /// <summary>A price of the bar without the adjustment for dividends, to compare it with the latest close.</summary>
    public static double? AsTraded(PriceBar bar, double? price) => bar.RealClose is { } realClose ? price * realClose / bar.Close : price;

    private static DateOnly MondayOf(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    /// <summary>6 significant digits: half the size, and plenty for a chart.</summary>
    private static double? Round(double? price) =>
        price is { } value ? SignificantDigits.Round(value, 6) : null;
}
