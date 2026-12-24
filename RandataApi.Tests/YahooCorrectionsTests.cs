using System.Text.Json;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class YahooCorrectionsTests
{
    [Theory]
    [InlineData("GSK.L", "2022-05-19", 17.5, 14.1030)] // before Haleon left
    [InlineData("GSK.L", "2022-08-18", 16.25, 16.25)] // after it
    [InlineData("SAN.PA", "2022-05-06", 3.33, 3.3119)] // on the first day
    [InlineData("NOVN.SW", "2022-03-08", 3.1, 2.9382)] // before the second of two demergers
    [InlineData("NOVN.SW", "2018-03-06", 2.8, 2.3459)] // before both
    [InlineData("HOLN.SW", "2025-05-19", 3.1, 1.5752)]
    [InlineData("6758.T", "2025-09-29", 12.5, 12.0068)] // on the first day
    [InlineData("AAPL", "2018-02-09", 0.63, 0.63)] // no demerger
    public void Dividends_before_a_demerger_are_lowered_like_the_prices(string symbol, string date, double amount, double expected) =>
        Assert.Equal(expected, YahooCorrections.CorrectDividend(new Dividend(symbol, DateOnly.Parse(date), amount)).Amount, 3);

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

    [Theory]
    [InlineData("SGSN.SW", "2023-03-30", 3.072449, 3.2)] // SGS paid 80 francs before the split of 25 to 1
    [InlineData("SGSN.SW", "2024-04-02", 3.2, 3.2)] // the dividend that could be taken in shares
    [InlineData("EL.PA", "2023-05-22", 3.23, 3.23)] // Yahoo lowered only the prices
    public void Dividends_before_a_share_dividend_are_as_they_were_paid(string symbol, string date, double amount, double expected) =>
        Assert.Equal(expected, YahooCorrections.CorrectDividend(new Dividend(symbol, DateOnly.Parse(date), amount)).Amount, 5);

    [Theory]
    [InlineData("HOLN.SW", "2025-06-13", 93.10, 47.30532, "2025-06-16", 48.06747)] // traded at 93.10, then 94.60
    [InlineData("6758.T", "2025-09-19", 4321, 4150.515, "2025-09-22", 4216.791)] // traded at 4321, then 4390
    [InlineData("EL.PA", "2024-05-03", 197.66524, 202.00, "2024-05-06", 198.40)] // traded at 202.00, then 198.40
    [InlineData("SGSN.SW", "2024-03-28", 84.01228, 87.50, "2024-04-02", 83.58)] // traded at 87.50, then 83.58
    public void Wrong_prices_are_corrected_once(
        string symbol, string dayBefore, double sent, double expected, string firstRightDay, double close)
    {
        List<PriceBar> bars = [SampleBars.Bar(DateOnly.Parse(dayBefore), sent), SampleBars.Bar(DateOnly.Parse(firstRightDay), close)];

        var corrected = YahooCorrections.CorrectPrices(symbol, bars);

        Assert.Equal(expected, corrected[0].RealClose!.Value, 3);
        Assert.Equal(expected / sent, corrected[0].High!.Value / bars[0].High!.Value, tolerance: 0.00001);
        Assert.Equal(bars[1], corrected[1]);
        Assert.Equal(corrected, YahooCorrections.CorrectPrices(symbol, corrected)); // also what happens after Yahoo repairs them
    }

    [Theory]
    [InlineData("HOLN.SW")]
    [InlineData("6758.T")]
    [InlineData("EL.PA")]
    [InlineData("SGSN.SW")]
    public void A_short_download_of_later_days_stays_as_it_is(string symbol)
    {
        List<PriceBar> bars = [SampleBars.Bar(new DateOnly(2026, 12, 22), 72), SampleBars.Bar(new DateOnly(2026, 12, 23), 73)];

        Assert.Equal(bars, YahooCorrections.CorrectPrices(symbol, bars));
    }
}
