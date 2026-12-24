using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RandataApi.Models;

namespace RandataApi.Services;

public sealed class YahooException(string message, bool symbolNotFound = false) : Exception(message)
{
    public bool SymbolNotFound => symbolNotFound;
}

/// <summary>Symbol as Yahoo writes it. Currency as Yahoo names it: "GBp" is British pence.</summary>
public sealed record YahooSymbolDetails(string? Symbol, string? Name, string? AssetType, string? Currency, DateOnly? FirstTradeDate);

/// <summary>Not checked yet. Oldest first. For some hours after a trading day ends, its bar has no prices.</summary>
public sealed record YahooHistory(YahooSymbolDetails Details, List<PriceBar> Bars, List<Dividend> Dividends);

public sealed class YahooClient(HttpClient httpClient, IOptions<RandataOptions> options, ILogger<YahooClient> logger)
{
    private static readonly Dictionary<string, string> AssetTypeByInstrumentType = new()
    {
        ["EQUITY"] = AssetTypes.Stock,
        ["ETF"] = AssetTypes.Etf,
        ["CURRENCY"] = AssetTypes.Fx,
        ["INDEX"] = AssetTypes.Index,
        ["CRYPTOCURRENCY"] = AssetTypes.Crypto,
        ["FUTURE"] = AssetTypes.Metal,
        ["COMMODITY"] = AssetTypes.Metal,
    };

    /// <summary>The end day is not included. No bars when Yahoo has no prices for these days.</summary>
    public async Task<YahooHistory> DownloadAsync(string symbol, DateOnly start, DateOnly end, CancellationToken cancellationToken = default)
    {
        // Yahoo wants moments, not days, and a trading day starts at another moment on every exchange.
        // One extra day on both sides is asked for, and dropped below by its date at the exchange.
        var url = $"v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval=1d&events=div"
            + $"&period1={UnixSeconds(start.AddDays(-1))}&period2={UnixSeconds(end.AddDays(1))}";

        using var answer = await GetAsync(url, symbol, cancellationToken);
        var history = ParseChart(symbol, answer.RootElement);
        history.Bars.RemoveAll(bar => bar.Date < start || bar.Date >= end);
        history.Dividends.RemoveAll(dividend => dividend.Date < start || dividend.Date >= end);
        return history;
    }

    /// <summary>Tries again with growing pauses when Yahoo limits the requests, has a problem or cannot be reached.</summary>
    private async Task<JsonDocument> GetAsync(string url, string symbol, CancellationToken cancellationToken)
    {
        var maxRetries = options.Value.YahooMaxRetries;
        for (var attempt = 1; ; attempt++)
        {
            string problem;
            try
            {
                using var response = await httpClient.GetAsync(url, cancellationToken);
                if (response.StatusCode != HttpStatusCode.TooManyRequests && response.StatusCode < HttpStatusCode.InternalServerError)
                    return await ReadJsonAsync(response, symbol, cancellationToken);
                problem = $"status {(int)response.StatusCode}";
            }
            catch (HttpRequestException error)
            {
                problem = error.Message;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                problem = $"no answer within {httpClient.Timeout.TotalSeconds} seconds";
            }

            if (attempt > maxRetries) throw new YahooException($"Yahoo gave no data for {symbol} after {attempt} attempts: {problem}.");
            var wait = TimeSpan.FromSeconds(options.Value.YahooRetrySeconds * Math.Pow(2, attempt - 1));
            logger.LogWarning("Yahoo request for {Symbol} failed (attempt {Attempt}): {Problem}. Waiting {Seconds}s...",
                symbol, attempt, problem, wait.TotalSeconds);
            await Task.Delay(wait, cancellationToken);
        }
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, string symbol, CancellationToken cancellationToken)
    {
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new YahooException($"Yahoo answered {(int)response.StatusCode} without data for {symbol}.");
        }
    }

    public static YahooHistory ParseChart(string symbol, JsonElement answer)
    {
        try
        {
            return ParseChartOrThrow(symbol, answer);
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException or FormatException)
        {
            // Yahoo documents nothing and can change its answers at any time.
            throw new YahooException($"Yahoo sent an answer in an unknown format for {symbol}: {error.Message}");
        }
    }

    private static YahooHistory ParseChartOrThrow(string symbol, JsonElement answer)
    {
        if (!answer.TryGetProperty("chart", out var chart))
            throw new YahooException($"Yahoo sent an answer without a chart for {symbol}.");

        if (chart.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var description = Text(error, "description") ?? "unknown error";
            // "Data doesn't exist for startDate = ..., endDate = ...": the symbol exists, these days have no prices.
            if (description.StartsWith("Data doesn't exist", StringComparison.Ordinal))
                return new YahooHistory(new YahooSymbolDetails(null, null, null, null, null), [], []);
            throw new YahooException($"{symbol}: {description}", symbolNotFound: Text(error, "code") == "Not Found");
        }

        var result = chart.GetProperty("result")[0];
        var metadata = result.GetProperty("meta");
        var exchangeOffset = TimeSpan.FromSeconds(metadata.GetProperty("gmtoffset").GetInt32());
        var dividends = ParseDividends(symbol, result, exchangeOffset);
        var bars = YahooCorrections.CorrectPrices(symbol, ParseBars(result, exchangeOffset));
        return new YahooHistory(ParseDetails(metadata), DividendAdjustment.Apply(bars, dividends), dividends);
    }

    private static YahooSymbolDetails ParseDetails(JsonElement metadata)
    {
        var instrumentType = Text(metadata, "instrumentType");
        return new YahooSymbolDetails(
            Text(metadata, "symbol"),
            Text(metadata, "longName") ?? Text(metadata, "shortName"),
            instrumentType is null ? null : AssetTypeByInstrumentType.GetValueOrDefault(instrumentType),
            Text(metadata, "currency"),
            metadata.TryGetProperty("firstTradeDate", out var firstTrade) && firstTrade.ValueKind == JsonValueKind.Number
                ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(firstTrade.GetInt64()).UtcDateTime)
                : null);
    }

    /// <summary>Yahoo adjusts these prices for splits, not for dividends.</summary>
    private static List<PriceBar> ParseBars(JsonElement result, TimeSpan exchangeOffset)
    {
        if (!result.TryGetProperty("timestamp", out var timestamps)) return [];

        var quote = result.GetProperty("indicators").GetProperty("quote")[0];
        var closes = Column(quote, "close");
        var opens = Column(quote, "open");
        var highs = Column(quote, "high");
        var lows = Column(quote, "low");
        var volumes = Column(quote, "volume");

        // While an exchange is open, Yahoo can send the current day twice: the last one is the newest.
        var bars = new SortedDictionary<DateOnly, PriceBar>();
        for (var index = 0; index < timestamps.GetArrayLength(); index++)
        {
            var close = Number(closes, index);
            var date = ExchangeDate(timestamps[index].GetInt64(), exchangeOffset);
            if (close is null)
            {
                bars.TryAdd(date, new PriceBar(date, null, null, null, null, null, null));
                continue;
            }

            bars[date] = new PriceBar(
                date, Number(opens, index), Number(highs, index), Number(lows, index), close, close, (long)(Number(volumes, index) ?? 0));
        }
        return [.. bars.Values];
    }

    private static List<Dividend> ParseDividends(string symbol, JsonElement result, TimeSpan exchangeOffset)
    {
        if (!result.TryGetProperty("events", out var events) || !events.TryGetProperty("dividends", out var dividends)) return [];
        return dividends.EnumerateObject()
            .Select(dividend => new Dividend(
                symbol,
                ExchangeDate(dividend.Value.GetProperty("date").GetInt64(), exchangeOffset),
                dividend.Value.GetProperty("amount").GetDouble()))
            .Where(dividend => dividend.Amount > 0)
            .Select(YahooCorrections.CorrectDividend)
            .OrderBy(dividend => dividend.Date)
            .ToList();
    }

    private static DateOnly ExchangeDate(long unixSeconds, TimeSpan exchangeOffset)
    {
        var localTime = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(exchangeOffset);
        // The offset is the one of today, so a midnight on the other side of a clock change can be
        // an hour or two early: exactly 22:00 or 23:00 means the next day.
        if (localTime is { Hour: >= 22, Minute: 0, Second: 0 }) localTime = localTime.AddHours(24 - localTime.Hour);
        return DateOnly.FromDateTime(localTime.DateTime);
    }

    private static string UnixSeconds(DateOnly date) =>
        new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    private static JsonElement? Column(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var column) && column.ValueKind == JsonValueKind.Array ? column : null;

    private static double? Number(JsonElement? column, int index) =>
        column is { } values && index < values.GetArrayLength() && values[index].ValueKind == JsonValueKind.Number
            ? values[index].GetDouble()
            : null;

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}
