using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class YahooClientTests
{
    // Two days in New York (opening at 14:30 UTC in winter) with a dividend on the second one, which is sent twice,
    // and a day that has no close yet.
    private const string Chart =
        """
        {"chart":{"result":[{
          "meta":{"currency":"USD","symbol":"TEST","instrumentType":"EQUITY","firstTradeDate":345479400,"gmtoffset":-18000,"longName":"Test Inc."},
          "timestamp":[1767623400,1767709800,1767733200,1767796200],
          "events":{"dividends":{"1767709800":{"amount":2.5,"date":1767709800}}},
          "indicators":{"quote":[
            {"open":[10,20,20,22],"high":[12,22,23,null],"low":[8,18,18,null],"close":[10,20,21,null],"volume":[100,200,300,null]}]}}],"error":null}}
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
                new PriceBar(new DateOnly(2026, 1, 5), 7.5, 9, 6, 7.5, 10, 100),
                new PriceBar(new DateOnly(2026, 1, 6), 20, 23, 18, 21, 21, 300),
                new PriceBar(new DateOnly(2026, 1, 7), null, null, null, null, null, null),
            ],
            history.Bars);
        Assert.Equal([new Dividend("TEST", new DateOnly(2026, 1, 6), 2.5)], history.Dividends);
        Assert.Equal(new YahooSymbolDetails("TEST", "Test Inc.", AssetTypes.Stock, "USD", new DateOnly(1980, 12, 12)), history.Details);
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

    [Theory]
    [InlineData("273.3999938964844", 273.4)]
    [InlineData("0.0007451234567", 0.0007451235)]
    [InlineData("124752.53125", 124752.5)]
    public void Prices_keep_seven_digits(string price, double expected)
    {
        var history = Parse(
            $$$"""
            {"chart":{"result":[{"meta":{"gmtoffset":0},"timestamp":[1767623400],
              "indicators":{"quote":[{"open":[{{{price}}}],"high":[{{{price}}}],"low":[{{{price}}}],"close":[{{{price}}}],"volume":[0]}]}}],"error":null}}
            """);

        Assert.Equal(new PriceBar(new DateOnly(2026, 1, 5), expected, expected, expected, expected, expected, 0), Assert.Single(history.Bars));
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

    [Theory]
    [InlineData("""{"chart":{"result":null,"error":null}}""")]
    [InlineData("""{"chart":{"result":[],"error":null}}""")]
    [InlineData("""{"chart":{"result":[{"meta":{}}],"error":null}}""")]
    [InlineData("""{"finance":{"result":null,"error":{"code":"Unauthorized"}}}""")]
    public void An_answer_in_an_unknown_format_is_a_yahoo_error(string json) =>
        Assert.False(Assert.Throws<YahooException>(() => Parse(json)).SymbolNotFound);

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(null)] // no connection
    public async Task A_temporary_problem_is_tried_again(HttpStatusCode? status)
    {
        var client = CreateClient(out var server, (status, "<html>"), (HttpStatusCode.OK, Chart));

        await client.DownloadAsync("^GSPC", new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1));

        Assert.Equal(2, server.RequestedPaths.Count);
        Assert.Equal("/v8/finance/chart/%5EGSPC", server.RequestedPaths[1]);
    }

    [Fact]
    public async Task An_answer_that_is_not_json_is_an_error()
    {
        var client = CreateClient(out _, (HttpStatusCode.OK, "<html>"));

        await Assert.ThrowsAsync<YahooException>(
            () => client.DownloadAsync("TEST", new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)));
    }

    [Fact]
    public async Task A_problem_that_stays_is_an_error()
    {
        var client = CreateClient(out var server, [.. Enumerable.Repeat(((HttpStatusCode?)null, ""), 6)]);

        await Assert.ThrowsAsync<YahooException>(
            () => client.DownloadAsync("TEST", new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)));
        Assert.Equal(6, server.RequestedPaths.Count);
    }

    private static YahooHistory Parse(string json) => YahooClient.ParseChart("TEST", JsonDocument.Parse(json).RootElement);

    private static YahooClient CreateClient(out ScriptedYahoo server, params (HttpStatusCode? Status, string Body)[] answers)
    {
        server = new ScriptedYahoo(answers);
        var httpClient = new HttpClient(server) { BaseAddress = new Uri("https://yahoo.test/") };
        return new YahooClient(httpClient, Options.Create(new RandataOptions { YahooRetrySeconds = 0 }), NullLogger<YahooClient>.Instance);
    }

    /// <summary>Gives one answer after the other. No status: the connection fails.</summary>
    private sealed class ScriptedYahoo((HttpStatusCode? Status, string Body)[] answers) : HttpMessageHandler
    {
        public List<string> RequestedPaths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = answers[RequestedPaths.Count];
            RequestedPaths.Add(request.RequestUri!.AbsolutePath);
            if (status is null) throw new HttpRequestException("No connection.");
            return Task.FromResult(new HttpResponseMessage(status.Value) { Content = new StringContent(body) });
        }
    }
}
