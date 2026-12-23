using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class YahooClientTests
{
    // Two days in New York (opening at 14:30 UTC in winter), the first one adjusted to half its price,
    // then the second day sent twice, and a day without prices.
    private const string Chart =
        """
        {"chart":{"result":[{
          "meta":{"currency":"USD","symbol":"TEST","instrumentType":"EQUITY","firstTradeDate":345479400,"gmtoffset":-18000,"longName":"Test Inc."},
          "timestamp":[1767623400,1767709800,1767733200,1767796200],
          "events":{"dividends":{"1767709800":{"amount":0.25,"date":1767709800}}},
          "indicators":{
            "quote":[{"open":[10,20,20,null],"high":[12,22,23,null],"low":[8,18,18,null],"close":[10,20,21,null],"volume":[100,200,300,null]}],
            "adjclose":[{"adjclose":[5,20,21,null]}]}}],"error":null}}
        """;

    private const string UnknownSymbol =
        """{"chart":{"result":null,"error":{"code":"Not Found","description":"No data found, symbol may be delisted"}}}""";

    private const string NoPrices =
        """{"chart":{"result":null,"error":{"code":"Bad Request","description":"Data doesn't exist for startDate = 1, endDate = 2"}}}""";

    [Fact]
    public void Prices_are_adjusted_and_each_day_appears_once()
    {
        var history = Parse(Chart);

        Assert.Equal(
            [
                new PriceBar(new DateOnly(2026, 1, 5), 5, 6, 4, 5, 100),
                new PriceBar(new DateOnly(2026, 1, 6), 20, 23, 18, 21, 300),
            ],
            history.Bars);
        Assert.Equal([new Dividend("TEST", new DateOnly(2026, 1, 6), 0.25)], history.Dividends);
        Assert.Equal(new YahooSymbolDetails("Test Inc.", AssetTypes.Stock, "USD", new DateOnly(1980, 12, 12)), history.Details);
    }

    [Theory]
    [InlineData("2026-01-05T00:00:00Z", 0, "2026-01-05")] // midnight in London, winter
    [InlineData("2026-07-05T23:00:00Z", 0, "2026-07-06")] // midnight in London, summer, seen with the offset of winter
    [InlineData("2026-01-05T00:00:00Z", 3600, "2026-01-05")] // and the other way round
    [InlineData("2026-01-05T00:00:00Z", 32400, "2026-01-05")] // 9 o'clock in Tokyo
    [InlineData("2026-01-04T23:00:00Z", 39600, "2026-01-05")] // 10 o'clock in Sydney
    public void The_date_of_a_bar_is_the_day_at_the_exchange(string moment, int offset, string expectedDate)
    {
        var timestamp = DateTimeOffset.Parse(moment).ToUnixTimeSeconds();
        var history = Parse(
            $$$"""
            {"chart":{"result":[{"meta":{"gmtoffset":{{{offset}}}},"timestamp":[{{{timestamp}}}],
              "indicators":{"quote":[{"open":[1],"high":[1],"low":[1],"close":[1],"volume":[0]}]}}],"error":null}}
            """);

        Assert.Equal(DateOnly.Parse(expectedDate), Assert.Single(history.Bars).Date);
    }

    [Fact]
    public void Days_without_prices_are_an_empty_history() => Assert.Empty(Parse(NoPrices).Bars);

    [Fact]
    public void An_unknown_symbol_is_an_error()
    {
        var error = Assert.Throws<YahooException>(() => Parse(UnknownSymbol));
        Assert.True(error.SymbolNotFound);
    }

    [Fact]
    public async Task Only_the_requested_days_are_returned()
    {
        var client = CreateClient(out _, (HttpStatusCode.OK, Chart));

        var history = await client.DownloadAsync("TEST", new DateOnly(2026, 1, 6), new DateOnly(2026, 1, 7));

        Assert.Equal(new DateOnly(2026, 1, 6), Assert.Single(history.Bars).Date);
    }

    [Fact]
    public async Task A_rate_limit_is_tried_again()
    {
        var client = CreateClient(out var server, (HttpStatusCode.TooManyRequests, "slow down"), (HttpStatusCode.OK, Chart));

        await client.DownloadAsync("^GSPC", new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1), retryBaseSeconds: 0);

        Assert.Equal(2, server.RequestedPaths.Count);
        Assert.Equal("/v8/finance/chart/%5EGSPC", server.RequestedPaths[1]);
    }

    [Fact]
    public async Task An_answer_that_is_not_json_is_an_error()
    {
        var client = CreateClient(out _, (HttpStatusCode.BadGateway, "<html>"));

        await Assert.ThrowsAsync<YahooException>(
            () => client.DownloadAsync("TEST", new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)));
    }

    private static YahooHistory Parse(string json) => YahooClient.ParseChart("TEST", JsonDocument.Parse(json).RootElement);

    private static YahooClient CreateClient(out FakeYahoo server, params (HttpStatusCode Status, string Body)[] answers)
    {
        server = new FakeYahoo(answers);
        var httpClient = new HttpClient(server) { BaseAddress = new Uri("https://yahoo.test/") };
        return new YahooClient(httpClient, Options.Create(new RandataOptions()), NullLogger<YahooClient>.Instance);
    }

    /// <summary>Gives the prepared answers one after the other.</summary>
    private sealed class FakeYahoo((HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        public List<string> RequestedPaths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = answers[RequestedPaths.Count];
            RequestedPaths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
