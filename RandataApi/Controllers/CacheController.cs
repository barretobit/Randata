using Microsoft.AspNetCore.Mvc;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

[ApiController]
[Route("finance/cache")]
public sealed class CacheController(PriceCache priceCache, AssetCatalog catalog, DocumentCache documents) : ControllerBase
{
    /// <summary>Cache status</summary>
    [HttpGet("status")]
    public object GetStatus() => priceCache.Status();

    /// <summary>All assets</summary>
    [HttpGet("all")]
    public Task<IActionResult> GetAll() => GetHistoriesAsync();

    /// <summary>Stocks</summary>
    [HttpGet("stocks")]
    public Task<IActionResult> GetStocks() => GetHistoriesAsync(AssetTypes.Stock);

    /// <summary>Indexes</summary>
    [HttpGet("indexes")]
    public Task<IActionResult> GetIndexes() => GetHistoriesAsync(AssetTypes.Index);

    /// <summary>Metals</summary>
    [HttpGet("metals")]
    public Task<IActionResult> GetMetals() => GetHistoriesAsync(AssetTypes.Metal);

    /// <summary>ETFs</summary>
    [HttpGet("etfs")]
    public Task<IActionResult> GetEtfs() => GetHistoriesAsync(AssetTypes.Etf);

    /// <summary>Cryptocurrencies</summary>
    [HttpGet("cryptos")]
    public Task<IActionResult> GetCryptos() => GetHistoriesAsync(AssetTypes.Crypto);

    /// <summary>Symbol</summary>
    /// <param name="symbol">Example: GC=F</param>
    [HttpGet("{symbol}")]
    public object GetSymbol(string symbol)
    {
        if (!priceCache.Histories.TryGetValue(symbol, out var history))
            throw ApiException.NotFound($"No cached data for symbol '{symbol}'.");
        return new { Symbol = catalog.Find(symbol)?.Symbol ?? symbol, history.Count, History = history };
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
