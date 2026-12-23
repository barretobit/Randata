namespace RandataApi.Models;

/// <summary>
/// Open, high, low and close are adjusted for splits and dividends: right for returns.
/// RealClose is adjusted for splits only: right for the value of a holding on that day. Null until it is downloaded.
/// </summary>
// A struct, so a year of every symbol fits in a few megabytes.
public readonly record struct PriceBar(
    DateOnly Date, double? Open, double? High, double? Low, double? Close, double? RealClose, long? Volume);

public readonly record struct SymbolPriceBar(
    string Symbol, DateOnly Date, double? Open, double? High, double? Low, double? Close, double? RealClose, long? Volume)
{
    public SymbolPriceBar(string symbol, PriceBar bar)
        : this(symbol, bar.Date, bar.Open, bar.High, bar.Low, bar.Close, bar.RealClose, bar.Volume)
    {
    }

    public PriceBar ToPriceBar() => new(Date, Open, High, Low, Close, RealClose, Volume);
}

public sealed record HistoryCoverage(string Symbol, DateOnly FirstDate, DateOnly LastDate);

public sealed record Dividend(string Symbol, DateOnly Date, double Amount);
