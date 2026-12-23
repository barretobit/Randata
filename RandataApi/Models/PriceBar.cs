namespace RandataApi.Models;

/// <summary>One stored day of one symbol. A struct, so the cache holds a year of every symbol in a few megabytes.</summary>
public readonly record struct PriceBar(DateOnly Date, double? Open, double? High, double? Low, double? Close, long? Volume);

/// <summary>A price bar together with its symbol, for lists that mix symbols.</summary>
public readonly record struct SymbolPriceBar(
    string Symbol, DateOnly Date, double? Open, double? High, double? Low, double? Close, long? Volume)
{
    public SymbolPriceBar(string symbol, PriceBar bar)
        : this(symbol, bar.Date, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume)
    {
    }

    public PriceBar ToPriceBar() => new(Date, Open, High, Low, Close, Volume);
}

/// <summary>First and last stored day of one symbol.</summary>
public sealed record HistoryCoverage(string Symbol, DateOnly FirstDate, DateOnly LastDate);

/// <summary>Missing days of one symbol, from Start up to but not including End.</summary>
public sealed record HistoryGap(string Symbol, DateOnly Start, DateOnly End);

public sealed record Dividend(string Symbol, DateOnly Date, double Amount);
