using System.Text.Json;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class DemergersTests
{
    [Theory]
    [InlineData("GSK.L", "2022-05-19", 17.5, 14.1030)] // before Haleon left
    [InlineData("GSK.L", "2022-08-18", 16.25, 16.25)] // after it
    [InlineData("SAN.PA", "2022-05-06", 3.33, 3.3119)] // on the first day
    [InlineData("NOVN.SW", "2022-03-08", 3.1, 2.9382)] // before the second of two demergers
    [InlineData("NOVN.SW", "2018-03-06", 2.8, 2.3459)] // before both
    [InlineData("HOLN.SW", "2025-05-19", 3.1, 1.5752)]
    [InlineData("AAPL", "2018-02-09", 0.63, 0.63)] // no demerger
    public void Dividends_before_a_demerger_are_lowered_like_the_prices(string symbol, string date, double amount, double expected) =>
        Assert.Equal(expected, Demergers.CorrectDividend(new Dividend(symbol, DateOnly.Parse(date), amount)).Amount, 3);

    [Fact]
    public void The_adjusted_prices_use_the_corrected_dividend()
    {
        // ABB closed at 31.78 and paid 0.82 on the next trading day. Yahoo shows 31.78 * 0.959302, but still 0.82.
        const string answer = """
            {"chart":{"result":[{
              "meta":{"symbol":"ABBN.SW","currency":"CHF","gmtoffset":3600},
              "timestamp":[1648191600,1648447200],
              "events":{"dividends":{"1648447200":{"amount":0.82,"date":1648447200}}},
              "indicators":{"quote":[{
                "open":[30.48663,29.8439],"high":[30.48663,29.8439],"low":[30.48663,29.8439],"close":[30.48663,29.8439],"volume":[1,1]}]}
            }],"error":null}}
            """;

        var history = YahooClient.ParseChart("ABBN.SW", JsonDocument.Parse(answer).RootElement);

        Assert.Equal(0.82 / 31.78, 1 - history.Bars[0].Close!.Value / history.Bars[0].RealClose!.Value, 6);
        Assert.Equal(0.7866276, Assert.Single(history.Dividends).Amount, 6);
    }

    [Fact]
    public void The_prices_that_Yahoo_forgot_to_lower_are_lowered()
    {
        // Holcim closed at 93.10 on Friday and at 94.60 on Monday, which Yahoo shows as 94.60 * 0.508113.
        var bars = Demergers.CorrectPrices("HOLN.SW", HolcimWeekend(93.10, 48.06747));

        Assert.Equal([47.30532, 48.06747], bars.Select(bar => bar.RealClose!.Value), Within(0.00001));
        Assert.Equal(94.60 / 93.10, bars[1].Close!.Value / bars[0].Close!.Value, 5);
        Assert.Equal(93.10 * 1.005 * 0.508113, bars[0].High!.Value, 5);
    }

    [Fact]
    public void Prices_that_Yahoo_has_repaired_stay_as_they_are()
    {
        var bars = HolcimWeekend(47.30532, 48.06747);

        Assert.Equal(bars, Demergers.CorrectPrices("HOLN.SW", bars));
    }

    [Fact]
    public void A_short_download_after_the_demerger_stays_as_it_is()
    {
        List<PriceBar> bars = [SampleBars.Bar(new DateOnly(2026, 12, 22), 72), SampleBars.Bar(new DateOnly(2026, 12, 23), 73)];

        Assert.Equal(bars, Demergers.CorrectPrices("HOLN.SW", bars));
    }

    private static List<PriceBar> HolcimWeekend(double friday, double monday) =>
        [SampleBars.Bar(new DateOnly(2025, 6, 13), friday), SampleBars.Bar(new DateOnly(2025, 6, 16), monday)];

    private static Func<double, double, bool> Within(double tolerance) =>
        (expected, actual) => Math.Abs(expected - actual) < tolerance;
}
