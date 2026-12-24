using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>
/// After a demerger outside the US, Yahoo lowers all earlier prices by the value of the company that left, but not the
/// earlier dividends. Compared with those prices the dividends are too high, for GSK by 24%. This lowers them by the
/// same factor. For Holcim, Yahoo also forgot most of the prices. A new demerger has to be added by hand: Yahoo does not
/// announce them.
/// </summary>
public static class Demergers
{
    /// <summary>
    /// FirstDay is the first day whose prices Yahoo did not lower. PriceFactor is the lowered close of an earlier day
    /// divided by the close as it was traded, without splits and without the later demergers in this list.
    /// LoweredFrom is only for a demerger where Yahoo lowered the last days before it and forgot all earlier ones.
    /// </summary>
    private sealed record Demerger(string Symbol, DateOnly FirstDay, double PriceFactor, DateOnly? LoweredFrom = null);

    private static readonly ILookup<string, Demerger> BySymbol = new Demerger[]
    {
        new("0700.HK", new(2022, 1, 20), 0.970602), // JD.com shares
        new("0700.HK", new(2023, 1, 5), 0.949779), // Meituan shares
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

    /// <summary>A dividend is a share of the close before its day, so one on the first day itself is lowered too.</summary>
    public static Dividend CorrectDividend(Dividend dividend)
    {
        var factor = BySymbol[dividend.Symbol]
            .Where(demerger => dividend.Date <= demerger.FirstDay)
            .Aggregate(1.0, (product, demerger) => product * demerger.PriceFactor);
        return factor < 1 ? dividend with { Amount = SignificantDigits.Round(dividend.Amount * factor, 7) } : dividend;
    }

    /// <summary>Lowers the prices that Yahoo forgot. The bars are as Yahoo sent them, sorted by date.</summary>
    public static List<PriceBar> CorrectPrices(string symbol, List<PriceBar> bars)
    {
        foreach (var demerger in BySymbol[symbol])
        {
            if (demerger.LoweredFrom is { } loweredFrom && FallsOn(loweredFrom, bars, demerger.PriceFactor))
                bars = [.. bars.Select(bar => bar.Date < loweredFrom ? Lower(bar, demerger.PriceFactor) : bar)];
        }
        return bars;
    }

    /// <summary>Whether the close falls by about this factor on that day. It no longer does once Yahoo repairs its prices.</summary>
    private static bool FallsOn(DateOnly day, List<PriceBar> bars, double factor)
    {
        var closeBefore = bars.LastOrDefault(bar => bar.Date < day && bar.Close is not null).Close;
        var closeAfter = bars.FirstOrDefault(bar => bar.Date >= day && bar.Close is not null).Close;
        return closeAfter / closeBefore < Math.Sqrt(factor);
    }

    private static PriceBar Lower(PriceBar bar, double factor) => bar with
    {
        Open = bar.Open * factor,
        High = bar.High * factor,
        Low = bar.Low * factor,
        Close = bar.Close * factor,
        RealClose = bar.RealClose * factor,
    };
}
