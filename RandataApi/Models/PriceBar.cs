namespace RandataApi.Models;

// A struct, so a year of every symbol fits in a few megabytes.
public readonly record struct PriceBar(DateOnly Date, double? Open, double? High, double? Low, double? Close, long? Volume);

public readonly record struct SymbolPriceBar(
    string Symbol, DateOnly Date, double? Open, double? High, double? Low, double? Close, long? Volume)
{
    public SymbolPriceBar(string symbol, PriceBar bar)
        : this(symbol, bar.Date, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume)
    {
    }

    public PriceBar ToPriceBar() => new(Date, Open, High, Low, Close, Volume);
}

public sealed record HistoryCoverage(string Symbol, DateOnly FirstDate, DateOnly LastDate);

/// <summary>End is not included.</summary>
public sealed record HistoryGap(string Symbol, DateOnly Start, DateOnly End);

public sealed record Dividend(string Symbol, DateOnly Date, double Amount);
