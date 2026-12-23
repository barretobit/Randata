using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>Yahoo Finance failed, or does not know the symbol.</summary>
public sealed class YahooException(string message, bool symbolNotFound = false) : Exception(message)
{
    public bool SymbolNotFound => symbolNotFound;
}

/// <summary>What Yahoo says about a symbol, next to its prices.</summary>
/// <param name="Currency">As Yahoo names it: "USD", "EUR", "GBp" for British pence, ...</param>
/// <param name="AssetType">One of <see cref="AssetTypes"/>, or null when Yahoo's own type matches none.</param>
public sealed record YahooSymbolDetails(string? Name, string? AssetType, string? Currency, DateOnly? FirstTradeDate);

/// <summary>Daily bars as Yahoo sent them (not checked yet), oldest first, adjusted for splits and dividends.</summary>
public sealed record YahooHistory(YahooSymbolDetails Details, List<PriceBar> Bars, List<Dividend> Dividends);

/// <summary>
/// Reads daily prices from Yahoo's chart endpoint. The same answer holds the name, type, currency
/// and first trading day of the symbol, so no other Yahoo endpoint is needed.
/// </summary>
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

    /// <summary>
    /// Daily bars from <paramref name="start"/> up to but not including <paramref name="end"/>.
    /// No bars when Yahoo has no prices for these days (holidays, weekends).
    /// </summary>
    public async Task<YahooHistory> DownloadAsync(string symbol, DateOnly start, DateOnly end, double retryBaseSeconds = 4)
    {
        // Yahoo wants moments, not days, and a trading day starts at another moment on every exchange.
        // One extra day on both sides is asked for, and dropped below by its date at the exchange.
        var url = $"v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval=1d&events=div%2Csplits&includeAdjustedClose=true"
            + $"&period1={UnixSeconds(start.AddDays(-1))}&period2={UnixSeconds(end.AddDays(1))}";

        using var answer = await GetAsync(url, symbol, retryBaseSeconds);
        var history = ParseChart(symbol, answer.RootElement);
        history.Bars.RemoveAll(bar => bar.Date < start || bar.Date >= end);
        history.Dividends.RemoveAll(dividend => dividend.Date < start || dividend.Date >= end);
        return history;
    }

    /// <summary>One request, repeated with growing pauses while Yahoo answers that there are too many.</summary>
    private async Task<JsonDocument> GetAsync(string url, string symbol, double retryBaseSeconds)
    {
        var maxRetries = options.Value.YahooMaxRetries;
        for (var attempt = 1; ; attempt++)
        {
            using var response = await httpClient.GetAsync(url);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                if (attempt > maxRetries) throw new YahooException($"Yahoo keeps limiting the requests for {symbol}.");
                var wait = TimeSpan.FromSeconds(retryBaseSeconds * Math.Pow(2, attempt - 1));
                logger.LogWarning("Rate limit hit for {Symbol} (attempt {Attempt}/{MaxRetries}). Waiting {Seconds}s...",
                    symbol, attempt, maxRetries, wait.TotalSeconds);
                await Task.Delay(wait);
                continue;
            }

            var body = await response.Content.ReadAsStringAsync();
            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                throw new YahooException($"Yahoo answered {(int)response.StatusCode} without data for {symbol}.");
            }
        }
    }

    /// <summary>Reads the JSON of the chart endpoint.</summary>
    public static YahooHistory ParseChart(string symbol, JsonElement answer)
    {
        if (!answer.TryGetProperty("chart", out var chart))
            throw new YahooException($"Yahoo sent an answer without a chart for {symbol}.");

        if (chart.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var description = Text(error, "description") ?? "unknown error";
            // "Data doesn't exist for startDate = ..., endDate = ...": the symbol exists, these days have no prices.
            if (description.StartsWith("Data doesn't exist", StringComparison.Ordinal))
                return new YahooHistory(new YahooSymbolDetails(null, null, null, null), [], []);
            throw new YahooException($"{symbol}: {description}", symbolNotFound: Text(error, "code") == "Not Found");
        }

        var result = chart.GetProperty("result")[0];
        var metadata = result.GetProperty("meta");
        var exchangeOffset = TimeSpan.FromSeconds(metadata.GetProperty("gmtoffset").GetInt32());
        return new YahooHistory(ParseDetails(metadata), ParseBars(result, exchangeOffset), ParseDividends(symbol, result, exchangeOffset));
    }

    private static YahooSymbolDetails ParseDetails(JsonElement metadata)
    {
        var instrumentType = Text(metadata, "instrumentType");
        return new YahooSymbolDetails(
            Text(metadata, "longName") ?? Text(metadata, "shortName"),
            instrumentType is null ? null : AssetTypeByInstrumentType.GetValueOrDefault(instrumentType),
            Text(metadata, "currency"),
            metadata.TryGetProperty("firstTradeDate", out var firstTrade) && firstTrade.ValueKind == JsonValueKind.Number
                ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(firstTrade.GetInt64()).UtcDateTime)
                : null);
    }

    private static List<PriceBar> ParseBars(JsonElement result, TimeSpan exchangeOffset)
    {
        if (!result.TryGetProperty("timestamp", out var timestamps)) return [];

        var indicators = result.GetProperty("indicators");
        var quote = indicators.GetProperty("quote")[0];
        var closes = Column(quote, "close");
        var opens = Column(quote, "open");
        var highs = Column(quote, "high");
        var lows = Column(quote, "low");
        var volumes = Column(quote, "volume");
        var adjustedCloses = indicators.TryGetProperty("adjclose", out var adjusted) ? Column(adjusted[0], "adjclose") : closes;

        // While an exchange is open, Yahoo can send the current day twice: the last one is the newest.
        var bars = new SortedDictionary<DateOnly, PriceBar>();
        for (var index = 0; index < timestamps.GetArrayLength(); index++)
        {
            var close = Number(closes, index);
            var open = Number(opens, index);
            var high = Number(highs, index);
            var low = Number(lows, index);
            if (close is null && open is null && high is null && low is null) continue;

            // Yahoo adjusts only the close for splits and dividends: the same ratio adjusts the other prices.
            var adjustedClose = Number(adjustedCloses, index);
            var ratio = adjustedClose / close;
            var date = ExchangeDate(timestamps[index].GetInt64(), exchangeOffset);
            bars[date] = new PriceBar(date, open * ratio, high * ratio, low * ratio, adjustedClose, (long)(Number(volumes, index) ?? 0));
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
            .OrderBy(dividend => dividend.Date)
            .ToList();
    }

    /// <summary>The calendar day of a moment at the exchange.</summary>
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
