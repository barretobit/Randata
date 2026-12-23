using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class MarketOverviewTests
{
    [Fact]
    public void Horizons_are_calendar_based()
    {
        var starts = MarketOverview.HorizonStarts(new DateOnly(2026, 9, 10));

        Assert.Equal(new DateOnly(2026, 9, 3), starts["1w"]);
        Assert.Equal(new DateOnly(2025, 12, 31), starts["ytd"]);
        Assert.Equal(new DateOnly(2025, 9, 10), starts["1y"]);
    }

    [Theory]
    [InlineData("2026-01-09", 5.0)] // a stored day
    [InlineData("2026-01-11", 5.0)] // Sunday: the close of Friday
    [InlineData("2026-01-19", 5.0)] // 10 days later, the longest gap allowed
    [InlineData("2026-01-20", null)]
    [InlineData("2026-01-04", null)] // before the first bar
    public void The_base_is_the_latest_close_on_or_before_the_start(string day, double? expected)
    {
        List<PriceBar> history = [SampleBars.Bar(new DateOnly(2026, 1, 5), 1), SampleBars.Bar(new DateOnly(2026, 1, 9), 5)];

        Assert.Equal(expected, MarketOverview.CloseOnOrBefore(history, DateOnly.Parse(day)));
    }

    [Fact]
    public void The_52_week_range_has_the_prices_as_they_were_traded()
    {
        var bar = new PriceBar(new DateOnly(2026, 1, 5), 90, 99, 81, 90, 100, 0);

        Assert.Equal(110, MarketOverview.AsTraded(bar, bar.High)!.Value, 9);
        Assert.Equal(99, MarketOverview.AsTraded(bar with { RealClose = null }, bar.High));
    }

    [Fact]
    public void The_weekly_line_keeps_the_last_close_of_each_week()
    {
        List<PriceBar> history =
        [
            SampleBars.Bar(new DateOnly(2024, 1, 5), 99), // more than a year ago
            SampleBars.Bar(new DateOnly(2025, 12, 29), 1), // Monday, the same week as 1 January
            SampleBars.Bar(new DateOnly(2026, 1, 2), 2),
            SampleBars.Bar(new DateOnly(2026, 1, 4), 3), // Sunday
            SampleBars.Bar(new DateOnly(2026, 1, 5), 4),
        ];

        Assert.Equal([3, 4], MarketOverview.WeeklyCloses(history, new DateOnly(2026, 1, 6)));
    }
}
