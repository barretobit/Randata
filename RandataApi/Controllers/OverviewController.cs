using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

[ApiController]
[Route("finance/overview")]
public sealed class OverviewController(
    MarketOverview marketOverview, DocumentCache documents, AssetCatalog catalog, PriceCache priceCache,
    PriceStore priceStore, ILogger<OverviewController> logger) : ControllerBase
{
    public sealed record SymbolCloses(string Symbol, string? Name, string? Type, string Source, int Count)
    {
        public required IEnumerable<DateOnly> Date { get; init; }
        public required IEnumerable<double?> Close { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement> Properties { get; init; } = [];
    }

    /// <summary>Market overview</summary>
    /// <remarks>Change over a horizon = close / base - 1.</remarks>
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

    /// <summary>Closing prices of one asset</summary>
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
