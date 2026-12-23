using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class PriceValidationTests
{
    private static readonly DateOnly Day = new(2026, 1, 5);

    [Theory]
    [InlineData(10, 11, 9, 10, true)]
    [InlineData(10, 9, 11, 10, false)] // high below low
    [InlineData(10, 11, 9, 12, false)] // close above high
    [InlineData(10, 11, 9, 11.05, true)] // within the tolerance of 0.5%
    [InlineData(0, 11, 9, 10, false)]
    [InlineData(-10, 11, 9, 10, false)]
    [InlineData(double.NaN, 11, 9, 10, false)]
    [InlineData(double.PositiveInfinity, 11, 9, 10, false)]
    public void Prices_must_be_positive_and_consistent(double open, double high, double low, double close, bool expected) =>
        Assert.Equal(expected, PriceValidation.IsValid(new PriceBar(Day, open, high, low, close, 0)));

    [Fact]
    public void A_missing_price_is_invalid() =>
        Assert.False(PriceValidation.IsValid(new PriceBar(Day, 10, 11, 9, null, 0)));

    [Theory]
    [InlineData(0.74)] // a crash after bad earnings
    [InlineData(1.15)]
    public void A_jump_that_stays_is_kept(double factor)
    {
        var bars = SampleBars.RandomWalk(150);
        for (var index = 90; index < bars.Count; index++) bars[index] = bars[index].Scale(factor);

        Assert.Empty(PriceValidation.FindSpikes(bars));
    }

    [Fact]
    public void A_jump_that_comes_straight_back_is_a_spike()
    {
        var bars = SampleBars.RandomWalk(150);
        bars[90] = bars[90].Scale(1.5);

        Assert.Equal([bars[90].Date], PriceValidation.FindSpikes(bars));
    }

    [Fact]
    public void A_crash_and_rebound_the_market_traded_through_is_kept()
    {
        var bars = SampleBars.RandomWalk(150, 0.012);
        var before = bars[89].Close!.Value;
        var crash = before * 0.88;
        var rebound = crash * 1.10;
        bars[90] = new PriceBar(bars[90].Date, before * 0.96, before * 0.97, crash * 0.99, crash, 0);
        bars[91] = new PriceBar(bars[91].Date, crash * 1.01, rebound * 1.01, crash * 0.995, rebound, 0);
        var factor = rebound / bars[92].Close!.Value;
        for (var index = 92; index < bars.Count; index++) bars[index] = bars[index].Scale(factor);

        Assert.Empty(PriceValidation.FindSpikes(bars));
    }

    [Fact]
    public void A_wrong_close_inside_a_stretched_range_is_a_spike()
    {
        var bars = SampleBars.RandomWalk(150);
        bars[90] = bars[90] with { High = bars[90].Close * 1.5, Close = bars[90].Close * 1.5 };

        Assert.Equal([bars[90].Date], PriceValidation.FindSpikes(bars));
    }

    [Fact]
    public void A_hundredfold_error_is_a_spike_even_with_little_history()
    {
        var bars = SampleBars.RandomWalk(10);
        bars[5] = bars[5].Scale(100);

        Assert.Equal([bars[5].Date], PriceValidation.FindSpikes(bars));
    }

    [Theory]
    [InlineData(1.3, false)] // large but possible: kept until the next bar shows more
    [InlineData(3, true)]
    public void The_last_bar_is_only_refused_above_the_hard_limit(double factor, bool isSpike)
    {
        var bars = SampleBars.RandomWalk(100);
        bars[^1] = bars[^1].Scale(factor);

        Assert.Equal(isSpike, PriceValidation.FindSpikes(bars).Contains(bars[^1].Date));
    }

    [Fact]
    public void The_audit_finds_invalid_bars_and_spikes_in_date_order()
    {
        var bars = SampleBars.RandomWalk(150);
        bars[60] = bars[60].Scale(1.5);
        bars[40] = bars[40] with { Low = bars[40].High * 2 };

        Assert.Equal([bars[40].Date, bars[60].Date], PriceValidation.FindSuspiciousDates(bars));
    }

    [Fact]
    public void Median_of_odd_and_even_counts()
    {
        Assert.Equal(2, PriceValidation.Median([3, 1, 2]));
        Assert.Equal(2.5, PriceValidation.Median([4, 1, 2, 3]));
    }
}
