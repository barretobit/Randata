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
    LatestPrices latestPrices, PriceStore priceStore, ILogger<OverviewController> logger) : ControllerBase
{
    public sealed record SymbolCloses(string Symbol, string? Name, string? Type, string Source, int Count)
    {
        public required IEnumerable<DateOnly> Date { get; init; }
        public required IEnumerable<double?> Close { get; init; }
        public required IEnumerable<double?> RealClose { get; init; }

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
    public async Task<SymbolCloses> GetSymbol(string symbol, DateOnly? from, DateOnly? to)
    {
        ApiException.ThrowIfReversed(from, to);
        var source = "database";
        List<PriceBar> bars;
        try
        {
            bars = await priceStore.GetHistoryAsync(symbol, from, to);
        }
        catch (DatabaseUnavailableException)
        {
            logger.LogWarning("Overview of {Symbol} served from memory.", symbol);
            source = "cache";
            bars = [.. priceCache.Histories.GetValueOrDefault(symbol, [])
                .Where(bar => bar.Date >= (from ?? DateOnly.MinValue) && bar.Date <= (to ?? DateOnly.MaxValue))];
        }
        if (bars.Count == 0 && await latestPrices.GetAsync(symbol) is null)
            throw ApiException.NotFound($"No data for symbol '{symbol}'.");

        var entry = catalog.Find(symbol);
        return new SymbolCloses(entry?.Symbol ?? symbol, entry?.Name, entry?.AssetType, source, bars.Count)
        {
            Date = bars.Select(bar => bar.Date),
            Close = bars.Select(bar => bar.Close),
            RealClose = bars.Select(bar => bar.RealClose),
            Properties = entry?.Properties ?? [],
        };
    }
}
