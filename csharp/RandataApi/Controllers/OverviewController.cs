using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

/// <summary>Small answers made for phones.</summary>
[ApiController]
[Tags("Finance: overview")]
[Route("finance/overview")]
public sealed class OverviewController(
    MarketOverview marketOverview, DocumentCache documents, AssetCatalog catalog, PriceCache priceCache,
    PriceStore priceStore, ILogger<OverviewController> logger) : ControllerBase
{
    /// <summary>Every closing price of one asset, oldest first, as two lists.</summary>
    public sealed record SymbolCloses(string Symbol, string? Name, string? Type, string Source, int Count)
    {
        public required IEnumerable<DateOnly> Date { get; init; }
        public required IEnumerable<double?> Close { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement> Properties { get; init; } = [];
    }

    /// <summary>Every asset's latest close, the close each horizon is measured from, 52-week range and weekly line</summary>
    /// <remarks>
    /// The change over a horizon is close / base - 1. Horizons (1d, 1w, 1m, 3m, 6m, ytd, 1y, 3y, 5y, 10y) count back
    /// from "as_of", the newest day of any asset. A horizon longer than the asset's history is null.
    /// </remarks>
    [HttpGet]
    public async Task<IActionResult> GetOverview()
    {
        try
        {
            return this.GzippedJson(await documents.GetAsync(DataLoader.OverviewDocument, () => marketOverview.BuildAsync(), CacheItemPriority.High));
        }
        catch (DatabaseUnavailableException)
        {
            // Sent without the long horizons, and not kept: the next request tries again.
            logger.LogWarning("Market overview served without the database.");
            return Ok(await marketOverview.BuildAsync(requireDatabase: false));
        }
    }

    /// <summary>Every daily close of one asset, as two lists. From memory (the last year) when the database is down</summary>
    [HttpGet("{symbol}")]
    public async Task<SymbolCloses> GetSymbol(string symbol)
    {
        var source = "database";
        List<PriceBar> bars = [];
        try
        {
            bars = await priceStore.GetHistoryAsync(symbol);
        }
        catch (DatabaseUnavailableException)
        {
            logger.LogWarning("Overview of {Symbol} served from memory.", symbol);
        }
        if (bars.Count == 0)
        {
            source = "cache";
            bars = priceCache.Histories.GetValueOrDefault(symbol) ?? throw ApiException.NotFound($"No data for symbol '{symbol}'.");
        }

        var closes = bars.Where(bar => bar.Close is not null).ToList();
        var entry = catalog.Find(symbol);
        return new SymbolCloses(symbol, entry?.Name, entry?.AssetType, source, closes.Count)
        {
            Date = closes.Select(bar => bar.Date),
            Close = closes.Select(bar => bar.Close),
            Properties = entry?.Properties ?? [],
        };
    }
}
