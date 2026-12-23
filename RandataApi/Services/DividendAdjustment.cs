using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>
/// Yahoo sends an adjusted close too, but it is wrong where the dividend has another unit than the price: for London it
/// takes off pounds from pence, and for UBS or Alibaba dollars from francs or Hong Kong dollars. For every other asset
/// this gives the same numbers as Yahoo.
/// </summary>
public static class DividendAdjustment
{
    /// <summary>The largest dividend of 262 assets in 10 years was 14% of the price. More than this is an error of Yahoo.</summary>
    private const double MaxShareOfPrice = 0.5;

    /// <summary>
    /// Every dividend lowers all prices before its day by the share of the last close that it paid out. The bars and the
    /// dividends are sorted by date. A dividend counts from the first close on its day or later.
    /// </summary>
    public static List<PriceBar> Apply(IReadOnlyList<PriceBar> bars, IReadOnlyList<Dividend> dividends)
    {
        var adjustedBars = new PriceBar[bars.Count];
        var factor = 1.0;
        var nextDividend = dividends.Count - 1;
        var hasLaterClose = false;
        for (var index = bars.Count - 1; index >= 0; index--)
        {
            var bar = bars[index];
            if (bar.RealClose is { } close)
            {
                for (; nextDividend >= 0 && dividends[nextDividend].Date > bar.Date; nextDividend--)
                {
                    var share = dividends[nextDividend].Amount / close;
                    if (hasLaterClose && share < MaxShareOfPrice) factor *= 1 - share;
                }
                hasLaterClose = true;
            }
            adjustedBars[index] = bar with
            {
                Open = Adjust(bar.Open), High = Adjust(bar.High), Low = Adjust(bar.Low), Close = Adjust(bar.RealClose), RealClose = Round(bar.RealClose),
            };
        }
        return [.. adjustedBars];

        double? Adjust(double? price) => Round(price * factor);
    }

    /// <summary>Yahoo calculates with 7 digits. The others are noise, such as 273.3999938964844 for 273.4.</summary>
    private static double? Round(double? price) => price is { } value ? SignificantDigits.Round(value, 7) : null;
}
