using Microsoft.AspNetCore.Mvc;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

/// <summary>The last year of prices, straight from memory. Works while the database is down.</summary>
[ApiController]
[Tags("Finance: cache")]
[Route("finance/cache")]
public sealed class CacheController(PriceCache priceCache, AssetCatalog catalog, DocumentCache documents) : ControllerBase
{
    /// <summary>How much is in memory, and since when</summary>
    [HttpGet("status")]
    public object GetStatus() => priceCache.Status();

    /// <summary>Every asset</summary>
    [HttpGet("all")]
    public Task<IActionResult> GetAll() => GetHistoriesAsync();

    /// <summary>Every stock</summary>
    [HttpGet("stocks")]
    public Task<IActionResult> GetStocks() => GetHistoriesAsync(AssetTypes.Stock);

    /// <summary>Every index</summary>
    [HttpGet("indexes")]
    public Task<IActionResult> GetIndexes() => GetHistoriesAsync(AssetTypes.Index);

    /// <summary>Every precious metal</summary>
    [HttpGet("metals")]
    public Task<IActionResult> GetMetals() => GetHistoriesAsync(AssetTypes.Metal);

    /// <summary>Every ETF</summary>
    [HttpGet("etfs")]
    public Task<IActionResult> GetEtfs() => GetHistoriesAsync(AssetTypes.Etf);

    /// <summary>Every cryptocurrency</summary>
    [HttpGet("cryptos")]
    public Task<IActionResult> GetCryptos() => GetHistoriesAsync(AssetTypes.Crypto);

    /// <summary>One symbol, for example GC=F</summary>
    [HttpGet("{symbol}")]
    public object GetSymbol(string symbol)
    {
        if (!priceCache.Histories.TryGetValue(symbol, out var history))
            throw ApiException.NotFound($"No cached data for symbol '{symbol}'.");
        return new { Symbol = symbol, history.Count, History = history };
    }

    private async Task<IActionResult> GetHistoriesAsync(string? assetType = null) =>
        this.GzippedJson(await documents.GetAsync($"cache:{assetType ?? "all"}", () =>
        {
            var wantedSymbols = assetType is null ? null : catalog.OfType(assetType).Select(entry => entry.Symbol).ToHashSet();
            var histories = priceCache.Histories
                .Where(entry => wantedSymbols is null || wantedSymbols.Contains(entry.Key))
                .Select(entry => new { Symbol = entry.Key, History = entry.Value })
                .ToList();
            return Task.FromResult<object>(new
            {
                Count = histories.Sum(entry => entry.History.Count),
                Symbols = histories.Count,
                Data = histories,
            });
        }));
}
