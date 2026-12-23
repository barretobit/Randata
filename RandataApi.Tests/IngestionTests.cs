using System.Text.Json;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class IngestionTests
{
    private static readonly DateOnly WindowStart = new(2016, 12, 23);

    [Fact]
    public void A_split_changes_every_stored_close_by_the_same_ratio()
    {
        var stored = SampleBars.RandomWalk(8);
        var afterSplit = stored.ConvertAll(bar => bar.Scale(0.5));

        Assert.True(SymbolIngestion.WasReadjusted(stored, afterSplit));
        Assert.False(SymbolIngestion.WasReadjusted(stored, stored));
    }

    [Theory]
    [InlineData(0.9999, true)] // a dividend of 0.01%
    [InlineData(1.0000005, false)] // rounding
    public void Even_a_small_dividend_is_noticed(double factor, bool expected)
    {
        var stored = SampleBars.RandomWalk(8);
        Assert.Equal(expected, SymbolIngestion.WasReadjusted(stored, stored.ConvertAll(bar => bar.PayDividend(factor))));
    }

    [Fact]
    public void A_dividend_that_yahoo_sends_days_later_is_noticed()
    {
        var stored = SampleBars.RandomWalk(8);
        var downloaded = stored.Select((bar, index) => index < 3 ? bar.PayDividend(0.98) : bar).ToList();

        Assert.True(SymbolIngestion.WasReadjusted(stored, downloaded));
    }

    [Fact]
    public void A_newest_day_that_was_still_open_is_no_readjustment()
    {
        var stored = SampleBars.RandomWalk(8);
        var downloaded = stored.ToList();
        downloaded[^1] = downloaded[^1].Scale(1.03);

        Assert.False(SymbolIngestion.WasReadjusted(stored, downloaded));
    }

    [Theory]
    [InlineData("2026-12-23", "2016-12-09")]
    [InlineData("2028-02-29", "2018-02-14")]
    public void History_starts_two_weeks_before_the_same_calendar_day(string today, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), SymbolIngestion.FirstDayOfHistory(DateOnly.Parse(today), 10));

    [Fact]
    public void The_ten_year_change_always_finds_a_stored_close()
    {
        for (var today = new DateOnly(2026, 12, 1); today.Year < 2032; today = today.AddDays(1))
        {
            // A closed exchange for up to 9 days before the start of the horizon.
            var lastTradingDay = MarketOverview.HorizonStarts(today)["10y"].AddDays(-9);
            Assert.True(SymbolIngestion.FirstDayOfHistory(today, 10) <= lastTradingDay, $"{today}");
        }
    }

    [Theory]
    [InlineData("2016-12-27", null, true)]
    [InlineData("2020-01-01", null, false)]
    [InlineData("2020-01-01", "2019-12-30", true)] // younger than the window
    [InlineData("2020-01-01", "1990-01-01", false)]
    public void Full_history_reaches_the_window_or_the_first_trading_day(string firstStored, string? inception, bool expected)
    {
        var asset = new Asset("TEST", "Test", AssetTypes.Stock, [], inception is null ? null : DateOnly.Parse(inception));
        var coverage = new HistoryCoverage("TEST", DateOnly.Parse(firstStored), new DateOnly(2026, 12, 22));

        Assert.Equal(expected, BulkJobs.HasFullHistory(asset, coverage, WindowStart, graceDays: 14));
    }

    [Fact]
    public void An_asset_without_stored_bars_has_no_full_history() =>
        Assert.False(BulkJobs.HasFullHistory(new Asset("TEST", "Test", AssetTypes.Stock, [], null), null, WindowStart, 14));

    [Fact]
    public void The_nightly_summary_names_the_failed_symbols()
    {
        var log = BulkJobs.Summarize(
            [new("AAPL", 8), new("ZZZ", 0, "ERROR: x"), new("BBB", 0, "ERROR: y")], 241, TimeSpan.FromSeconds(90));

        Assert.Equal("WARNING", log.Level);
        Assert.False(log.Success);
        Assert.Equal(8, log.RowsWritten);
        Assert.Equal(
            "Daily ingestion finished in 1.5 minutes: 3 symbols, 8 rows written, 2 failed (BBB, ZZZ); "
            + "241 old rows deleted.", log.Message);
    }

    [Fact]
    public void Every_key_has_exactly_one_night_per_cycle()
    {
        var today = new DateOnly(2026, 12, 23);
        foreach (var key in new[] { "AAPL", "^GSPC", "NESN.SW" })
            Assert.Single(Enumerable.Range(0, 30), day => Rotation.IsDue(key, today.AddDays(day), 30));
    }

    [Theory]
    [InlineData("2026-12-23T21:29:59", "2026-12-22T21:30:00")]
    [InlineData("2026-12-23T21:30:00", "2026-12-23T21:30:00")]
    [InlineData("2027-01-01T03:00:00", "2026-12-31T21:30:00")]
    public void The_last_planned_run_is_never_later_than_now(string now, string expected) =>
        Assert.Equal(DateTime.Parse(expected), NightlyIngestion.LastPlannedRun(DateTime.Parse(now), new TimeOnly(21, 30)));

    [Fact]
    public void Property_changes_set_replace_and_remove()
    {
        var current = Properties("""{"region":"US","unit":"oz","currency":"USD"}""");

        var merged = AssetEditor.MergeProperties(current, Properties("""{"region":"KR","unit":null,"display":"X"}"""));

        Assert.Equal(["currency", "display", "region"], merged.Keys.Order());
        Assert.Equal("KR", merged["region"].GetString());
        Assert.Equal(3, current.Count);
    }

    private static Dictionary<string, JsonElement> Properties(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
}
