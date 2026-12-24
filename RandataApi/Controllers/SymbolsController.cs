using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

/// <summary>The catalog, and every stored symbol, tracked or not.</summary>
[ApiController]
[Route("finance")]
public sealed class SymbolsController(AssetCatalog catalog, LatestPrices latestPrices, PriceStore priceStore) : ControllerBase
{
    /// <summary>Asset catalog</summary>
    [HttpGet("assets")]
    public Dictionary<string, IEnumerable<CatalogEntry>> GetAssets() => catalog.ByGroup();

    /// <summary>Latest day per symbol</summary>
    [HttpGet("last-updated")]
    public async Task<IEnumerable<object>> GetLastUpdated() =>
        (await priceStore.GetCoverageAsync()).Select(entry => new { entry.Symbol, entry.LastDate });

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
