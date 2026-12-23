using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>One asset of the market overview. Prices, except the latest close, have 6 significant digits.</summary>
public sealed record OverviewAsset
{
    public required string Symbol { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public DateOnly Date { get; init; }
    public double Close { get; init; }

    /// <summary>The close each horizon is measured from: change = close / base - 1. Null before the asset's first bar.</summary>
    public required Dictionary<string, double?> Base { get; init; }

    [JsonPropertyName("high_52w")]
    public double? High52Weeks { get; init; }

    [JsonPropertyName("low_52w")]
    public double? Low52Weeks { get; init; }

    /// <summary>The last close of each week of the last year, oldest first.</summary>
    public required List<double> Weekly { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> Properties { get; init; } = [];
}

/// <summary>
/// A small summary of every tracked asset for phones: latest close, the close each horizon (1 day to 10 years)
/// is measured from, the 52-week range and a weekly line.
///
/// Horizons are calendar based and count back from the newest bar of any asset, not from today, so a late
/// nightly ingestion never shortens them. Horizons inside the price cache are read from it, older ones from
/// the database with one small query each.
/// </summary>
public sealed class MarketOverview(AssetCatalog catalog, PriceCache priceCache, PriceStore priceStore)
{
    /// <summary>How many days before the start of a horizon its base may lie: enough for weekends and long holidays.</summary>
    private const int BaseSearchDays = 10;

    private const int MaxBaseRows = 50_000;

    private static readonly string[] Horizons = ["1d", "1w", "1m", "3m", "6m", "ytd", "1y", "3y", "5y", "10y"];

    /// <summary>
    /// Builds the overview. Without the database it fails, or, when <paramref name="requireDatabase"/> is false,
    /// leaves out the horizons that are older than the price cache.
    /// </summary>
    public async Task<object> BuildAsync(bool requireDatabase = true)
    {
        var histories = priceCache.Histories;
        var newestDay = histories.Count > 0 ? histories.Values.Max(history => history[^1].Date) : UtcClock.Today;
        var starts = HorizonStarts(newestDay);

        var oldestCachedStart = priceCache.WindowStart.AddDays(BaseSearchDays);
        var databaseBases = new Dictionary<string, Dictionary<string, double>>();
        foreach (var (horizon, start) in starts.Where(entry => entry.Value < oldestCachedStart))
        {
            try
            {
                databaseBases[horizon] = await ReadBasesAsync(start);
            }
            catch (DatabaseUnavailableException) when (!requireDatabase)
            {
                break;
            }
        }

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
                High52Weeks = Round(lastYear.Max(bar => bar.High ?? bar.Close)),
                Low52Weeks = Round(lastYear.Min(bar => bar.Low ?? bar.Close)),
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

    /// <summary>The day each horizon, except 1 day, is measured from.</summary>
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

    /// <summary>The latest close on or before a day, or null when it is older than <see cref="BaseSearchDays"/>.</summary>
    public static double? CloseOnOrBefore(List<PriceBar> history, DateOnly day)
    {
        var index = history.FindLastIndex(bar => bar.Date <= day);
        return index >= 0 && history[index].Date >= day.AddDays(-BaseSearchDays) ? history[index].Close : null;
    }

    /// <summary>The last close of each calendar week of the last 52 weeks, oldest first.</summary>
    public static List<double> WeeklyCloses(List<PriceBar> history, DateOnly today) =>
        history
            .Where(bar => bar.Date >= today.AddDays(-52 * 7) && bar.Close is not null)
            .GroupBy(bar => MondayOf(bar.Date))
            .Select(week => week.Last().Close!.Value)
            .ToList();

    private async Task<Dictionary<string, double>> ReadBasesAsync(DateOnly start)
    {
        var bases = new Dictionary<string, double>();
        // Sorted by symbol then date, so the latest close of each symbol wins.
        foreach (var bar in await priceStore.GetBarsBetweenAsync(start.AddDays(-BaseSearchDays), start, MaxBaseRows))
            if (bar.Close is { } close)
                bases[bar.Symbol] = close;
        return bases;
    }

    private static DateOnly MondayOf(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    /// <summary>6 significant digits: plenty for a chart or a percentage, and half the size.</summary>
    private static double? Round(double? price) =>
        price is { } value ? double.Parse(value.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : null;
}
