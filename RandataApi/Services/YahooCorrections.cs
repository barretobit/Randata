using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>
/// Corrects what Yahoo gets wrong at demergers outside the US and at dividends paid in shares. New ones have to be added
/// by hand: Yahoo does not announce them.
/// </summary>
public static class YahooCorrections
{
    /// <summary>
    /// Yahoo lowers all prices before a demerger by the value of the company that left, but not the earlier dividends.
    /// Compared with those prices the dividends are too high, for GSK by 24%. They are lowered here by the same factor.
    /// FirstDay is the first day whose prices Yahoo did not lower. PriceFactor is the lowered close of an earlier day
    /// divided by the close as it was traded, without splits and without the later demergers in this list.
    /// LoweredFrom is only for a demerger where Yahoo lowered the last days before it and forgot all earlier ones.
    /// </summary>
    private sealed record Demerger(string Symbol, DateOnly FirstDay, double PriceFactor, DateOnly? LoweredFrom = null);

    private static readonly ILookup<string, Demerger> Demergers = new Demerger[]
    {
        new("0700.HK", new(2022, 1, 20), 0.970602), // JD.com shares
        new("0700.HK", new(2023, 1, 5), 0.949779), // Meituan shares
        new("6758.T", new(2025, 9, 29), 0.960545, LoweredFrom: new(2025, 9, 22)), // Sony Financial Group
        new("ABBN.SW", new(2022, 10, 3), 0.959302), // Accelleron
        new("ATCO-A.ST", new(2018, 6, 13), 0.760869), // Epiroc
        new("BHP.AX", new(2022, 5, 25), 0.890408), // Woodside shares
        new("GSK.L", new(2022, 7, 18), 0.805886), // Haleon
        new("HOLN.SW", new(2025, 6, 23), 0.508113, LoweredFrom: new(2025, 6, 16)), // Amrize
        new("MBG.DE", new(2021, 12, 10), 0.831748), // Daimler Truck
        new("NOVN.SW", new(2019, 4, 9), 0.883991), // Alcon
        new("NOVN.SW", new(2023, 10, 4), 0.947792), // Sandoz
        new("RELIANCE.NS", new(2023, 7, 20), 0.923000), // Jio Financial Services
        new("SAN.PA", new(2022, 5, 6), 0.994567), // Euroapi
        new("SIE.DE", new(2020, 9, 28), 0.901460), // Siemens Energy
        new("ULVR.L", new(2025, 12, 8), 0.950628), // Magnum Ice Cream
    }.ToLookup(demerger => demerger.Symbol, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A dividend that holders could take in cash or in new shares. Yahoo lists the cash, but it also lowered all earlier
    /// prices as if everybody took the shares. That counts the dividend twice, so the prices are raised again here.
    /// SharePrice is the price of a new share, as the company published it. DividendsLowered is for a stock where Yahoo
    /// lowered the earlier dividends too.
    /// </summary>
    private sealed record ShareDividend(DateOnly Day, double Amount, double SharePrice, bool DividendsLowered = false)
    {
        /// <summary>By how much Yahoo lowered the prices.</summary>
        public double PriceFactor => 1 / (1 + Amount / SharePrice);
    }

    private static readonly Dictionary<string, ShareDividend> ShareDividends = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EL.PA"] = new(new(2024, 5, 6), Amount: 3.95, SharePrice: 180.12),
        ["SGSN.SW"] = new(new(2024, 4, 2), Amount: 3.20, SharePrice: 77.08, DividendsLowered: true),
    };

    public static Dividend CorrectDividend(Dividend dividend)
    {
        // A dividend is a share of the close before its day, so one on the first day of a demerger is lowered too.
        var factor = Demergers[dividend.Symbol]
            .Where(demerger => dividend.Date <= demerger.FirstDay)
            .Aggregate(1.0, (product, demerger) => product * demerger.PriceFactor);
        if (ShareDividends.GetValueOrDefault(dividend.Symbol) is { DividendsLowered: true } shareDividend && dividend.Date < shareDividend.Day)
            factor /= shareDividend.PriceFactor;
        return dividend with { Amount = factor == 1 ? dividend.Amount : SignificantDigits.Round(dividend.Amount * factor, 7) };
    }

    /// <summary>The bars are as Yahoo sent them, sorted by date. Prices that Yahoo has repaired stay as they are.</summary>
    public static List<PriceBar> CorrectPrices(string symbol, List<PriceBar> bars)
    {
        foreach (var demerger in Demergers[symbol])
        {
            if (demerger.LoweredFrom is { } loweredFrom && FallsOn(loweredFrom, bars, demerger.PriceFactor))
                bars = MultiplyBefore(loweredFrom, bars, demerger.PriceFactor);
        }
        if (ShareDividends.GetValueOrDefault(symbol) is { } shareDividend && !FallsOn(shareDividend.Day, bars, shareDividend.PriceFactor))
            bars = MultiplyBefore(shareDividend.Day, bars, 1 / shareDividend.PriceFactor);
        return bars;
    }

    /// <summary>Whether the close falls by about this factor on that day, so the prices before it are not lowered.</summary>
    private static bool FallsOn(DateOnly day, List<PriceBar> bars, double factor)
    {
        var closeBefore = bars.LastOrDefault(bar => bar.Date < day && bar.Close is not null).Close;
        var closeAfter = bars.FirstOrDefault(bar => bar.Date >= day && bar.Close is not null).Close;
        return closeAfter / closeBefore < Math.Sqrt(factor);
    }

    private static List<PriceBar> MultiplyBefore(DateOnly day, List<PriceBar> bars, double factor) =>
        [.. bars.Select(bar => bar.Date < day ? Multiply(bar, factor) : bar)];

    private static PriceBar Multiply(PriceBar bar, double factor) => bar with
    {
        Open = bar.Open * factor,
        High = bar.High * factor,
        Low = bar.Low * factor,
        Close = bar.Close * factor,
        RealClose = bar.RealClose * factor,
    };
}
