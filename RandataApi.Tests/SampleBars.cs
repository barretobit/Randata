using RandataApi.Models;

namespace RandataApi.Tests;

public static class SampleBars
{
    public static readonly DateOnly FirstDay = new(2024, 1, 1);

    public static PriceBar Bar(DateOnly date, double close) => new(date, close, close * 1.005, close * 0.995, close, close, 1000);

    /// <summary>One bar per day around 100. The same numbers on every run, with moves of about <paramref name="dailyMove"/>.</summary>
    public static List<PriceBar> RandomWalk(int days, double dailyMove = 0.015)
    {
        var random = new Random(7);
        var close = 100.0;
        var bars = new List<PriceBar>();
        for (var day = 0; day < days; day++)
        {
            bars.Add(Bar(FirstDay.AddDays(day), close));
            close *= 1 + (random.NextDouble() * 2 - 1) * dailyMove;
        }
        return bars;
    }

    /// <summary>What a split does to the earlier bars.</summary>
    public static PriceBar Scale(this PriceBar bar, double factor) =>
        bar.PayDividend(factor) with { RealClose = bar.RealClose * factor };

    /// <summary>What a later dividend does to the earlier bars: the real close stays.</summary>
    public static PriceBar PayDividend(this PriceBar bar, double factor) =>
        bar with { Open = bar.Open * factor, High = bar.High * factor, Low = bar.Low * factor, Close = bar.Close * factor };
}
