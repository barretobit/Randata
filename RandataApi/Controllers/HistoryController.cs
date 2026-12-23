using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

[ApiController]
[Route("finance")]
public sealed class HistoryController(
    AssetCatalog catalog, PriceCache priceCache, LatestPrices latestPrices, PriceStore priceStore, LogStore logStore, DocumentCache documents,
    HistoryDocuments historyDocuments, IOptions<JsonOptions> jsonOptions, ILogger<HistoryController> logger) : ControllerBase
{
    private const int MaxRangeRows = 50_000;
    private const int RowsPerFlush = 2_000;

    /// <summary>Full history</summary>
    [HttpGet("history/all")]
    public async Task GetAll([Range(1, 500_000)] int limit = 50_000)
    {
        await using var bars = priceStore.StreamAllBarsAsync(limit).GetAsyncEnumerator();
        // Read before the answer starts, so an unreachable database is still answered with a proper error.
        var hasBar = await bars.MoveNextAsync();

        Response.ContentType = "application/json";
        var body = Response.BodyWriter;
        await using var json = new Utf8JsonWriter(body);
        json.WriteStartObject();
        json.WriteStartArray("data");
        var count = 0;
        DateOnly? from = null, to = null;
        while (hasBar)
        {
            var bar = bars.Current;
            JsonSerializer.Serialize(json, bar, jsonOptions.Value.JsonSerializerOptions);
            from = from is null || bar.Date < from ? bar.Date : from;
            to = to is null || bar.Date > to ? bar.Date : to;
            if (++count % RowsPerFlush == 0) await body.FlushAsync();
            hasBar = await bars.MoveNextAsync();
        }
        json.WriteEndArray();
        json.WriteNumber("count", count);
        json.WriteString("from", from?.ToString("yyyy-MM-dd"));
        json.WriteString("to", to?.ToString("yyyy-MM-dd"));
        json.WriteEndObject();
    }

    /// <summary>History between two dates</summary>
    /// <remarks>At most 50,000 bars.</remarks>
    [HttpGet("history/range")]
    public async Task<IActionResult> GetRange([Required] DateOnly? from, [Required] DateOnly? to)
    {
        ApiException.ThrowIfReversed(from, to);
        return this.GzippedJson(await documents.GetAsync($"history_range:{from:yyyy-MM-dd}:{to:yyyy-MM-dd}", async () =>
        {
            var isCached = priceCache.IsLoaded && from >= priceCache.WindowStart;
            var bars = isCached
                ? CachedBarsBetween(from!.Value, to!.Value)
                : await priceStore.GetBarsBetweenAsync(from!.Value, to!.Value, MaxRangeRows + 1);
            if (bars.Count > MaxRangeRows)
                throw new ApiException(StatusCodes.Status413PayloadTooLarge, $"Date range exceeds the {MaxRangeRows:N0}-row limit.");
            return new { bars.Count, From = from, To = to, Data = bars, Source = isCached ? "cache" : "database" };
        }));
    }

    /// <summary>History of one year</summary>
    [HttpGet("history/year/{year:int}")]
    public async Task<IActionResult> GetYear([Range(1970, 2200)] int year) =>
        this.GzippedJson(await historyDocuments.GetYearAsync(year));

    /// <summary>Dividends</summary>
    [HttpGet("dividends")]
    public async Task<IActionResult> GetDividends()
    {
        try
        {
            return this.GzippedJson(await historyDocuments.GetDividendsAsync());
        }
        catch (Exception error)
        {
            logger.LogWarning("Dividends are unavailable: {Error}", error.Message);
            throw new ApiException(StatusCodes.Status503ServiceUnavailable, "Dividends are unavailable right now.");
        }
    }

    /// <summary>Latest day per symbol</summary>
    [HttpGet("last-updated")]
    public async Task<IEnumerable<object>> GetLastUpdated() =>
        (await priceStore.GetCoverageAsync()).Select(entry => new { entry.Symbol, entry.LastDate });

    /// <summary>Asset catalog</summary>
    [HttpGet("assets")]
    public Dictionary<string, IEnumerable<CatalogEntry>> GetAssets() => catalog.ByGroup();

    /// <summary>Logs, last 90 days</summary>
    [HttpGet("logs/all")]
    public async Task<object> GetAllLogs()
    {
        var logs = await logStore.GetSinceAsync(DateTime.UnixEpoch);
        return new { logs.Count, Logs = logs };
    }

    /// <summary>Latest price of any symbol</summary>
    [HttpGet("symbol/{symbol}")]
    public async Task<object> GetSymbol(string symbol)
    {
        var bar = await latestPrices.GetAsync(symbol) ?? throw NoData(symbol);
        var answer = DescribeSymbol(symbol);
        answer["latest"] = bar;
        return answer;
    }

    /// <summary>History of any symbol</summary>
    [HttpGet("symbol/{symbol}/history")]
    public async Task<object> GetSymbolHistory(string symbol, DateOnly? from, DateOnly? to)
    {
        ApiException.ThrowIfReversed(from, to);
        var history = await priceStore.GetHistoryAsync(symbol, from, to);
        if (history.Count == 0 && await latestPrices.GetAsync(symbol) is null) throw NoData(symbol);
        var answer = DescribeSymbol(symbol);
        answer["count"] = history.Count;
        answer["history"] = history;
        return answer;
    }

    private List<SymbolPriceBar> CachedBarsBetween(DateOnly from, DateOnly to) =>
        priceCache.Histories
            .SelectMany(entry => entry.Value
                .Where(bar => bar.Date >= from && bar.Date <= to)
                .Select(bar => new SymbolPriceBar(entry.Key, bar)))
            .Take(MaxRangeRows + 1)
            .ToList();

    private Dictionary<string, object?> DescribeSymbol(string symbol)
    {
        if (catalog.Find(symbol) is not { } entry) return new Dictionary<string, object?> { ["symbol"] = symbol };

        var answer = new Dictionary<string, object?> { ["symbol"] = entry.Symbol, ["name"] = entry.Name };
        foreach (var field in new[] { "display", "region", "unit", "currency" })
            if (entry.Properties.TryGetValue(field, out var value))
                answer[field] = value;
        return answer;
    }

    private static ApiException NoData(string symbol) => ApiException.NotFound($"No data for symbol '{symbol}'.");
}
