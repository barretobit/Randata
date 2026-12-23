using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class DividendAdjustmentTests
{
    private static readonly DateOnly Day = new(2026, 1, 5);

    [Fact]
    public void Every_dividend_lowers_all_earlier_prices()
    {
        var bars = Adjust([100, 100, 200, 200], (1, 10), (3, 20));

        // 0.9 * 0.9, then 0.9 for the days before the second dividend only.
        Assert.Equal([81, 90, 180, 200], bars.Select(bar => bar.Close!.Value));
        Assert.Equal([100, 100, 200, 200], bars.Select(bar => bar.RealClose!.Value));
        Assert.Equal(81 * 1.005, bars[0].High!.Value, 4);
    }

    [Fact]
    public void Without_dividends_both_closes_are_the_same() =>
        Assert.All(Adjust([1, 2, 3]), bar => Assert.Equal(bar.RealClose, bar.Close));

    [Fact]
    public void A_dividend_on_a_closed_day_counts_on_the_next_one() =>
        Assert.Equal([90, 100], Adjust([100, null, 100], (1, 10)).Where(bar => bar.Close is not null).Select(bar => bar.Close!.Value));

    [Theory]
    [InlineData(2)] // that day has no close yet
    [InlineData(3)] // that day has not begun
    public void A_dividend_counts_only_when_its_day_has_a_close(int day) =>
        Assert.Equal([100, 100], Adjust([100, 100, null], (day, 10)).Take(2).Select(bar => bar.Close!.Value));

    [Fact]
    public void An_impossible_dividend_is_ignored() =>
        Assert.Equal([100, 100], Adjust([100, 100], (1, 191)).Select(bar => bar.Close!.Value));

    private static List<PriceBar> Adjust(double?[] closes, params (int Day, double Amount)[] dividends) => DividendAdjustment.Apply(
        [.. closes.Select((close, index) => close is { } price
            ? SampleBars.Bar(Day.AddDays(index), price)
            : new PriceBar(Day.AddDays(index), null, null, null, null, null, null))],
        [.. dividends.Select(dividend => new Dividend("TEST", Day.AddDays(dividend.Day), dividend.Amount))]);
}
