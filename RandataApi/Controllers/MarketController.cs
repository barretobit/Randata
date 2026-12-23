using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

[ApiController]
[Route("finance")]
public sealed class MarketController(AssetCatalog catalog, LatestPrices latestPrices, PriceStore priceStore) : ControllerBase
{
    private sealed record AssetClass(
        string AssetType, string Label, Func<CatalogEntry, string, bool> Matches, params string[] Fields);

    private static readonly AssetClass Fx = new(
        AssetTypes.Fx, "FX pair", (entry, pair) => IsSame(entry.Symbol, pair + "=X"), "display", "currency");

    private static readonly AssetClass Indexes = new(
        AssetTypes.Index, "Index", (entry, code) => IsSame(entry.Symbol, "^" + code), "region", "currency");

    private static readonly AssetClass Metals = new(
        AssetTypes.Metal, "Precious metal", (entry, metal) => IsSame(entry.Name, metal), "display", "unit", "currency");

    private static readonly AssetClass Stocks = new(
        AssetTypes.Stock, "Stock", (entry, symbol) => IsSame(entry.Symbol, symbol), "currency");

    private static readonly AssetClass Etfs = new(
        AssetTypes.Etf, "ETF", (entry, symbol) => IsSame(entry.Symbol, symbol), "currency");

    private static readonly AssetClass Crypto = new(
        AssetTypes.Crypto, "Cryptocurrency", (entry, symbol) => IsSame(entry.Symbol, symbol), "display", "currency");

    /// <summary>FX rates</summary>
    [HttpGet("fx/rates")]
    public Task<IEnumerable<object>> GetFxRates() => GetLatestOfAllAsync(Fx);

    /// <summary>FX rate</summary>
    /// <param name="pair">Example: EURUSD</param>
    [HttpGet("fx/rates/{pair}")]
    public Task<object> GetFxRate(string pair) => GetLatestAsync(Fx, pair);

    /// <summary>FX rate history</summary>
    /// <param name="pair">Example: EURUSD</param>
    [HttpGet("fx/rates/{pair}/history")]
    public Task<object> GetFxHistory(string pair, DateOnly? from, DateOnly? to) =>
        GetHistoryAsync(Fx, pair, from, to);

    /// <summary>Indexes</summary>
    [HttpGet("indexes")]
    public Task<IEnumerable<object>> GetIndexes() => GetLatestOfAllAsync(Indexes);

    /// <summary>Index</summary>
    /// <param name="symbol">Without the ^. Example: GSPC</param>
    [HttpGet("indexes/{symbol}")]
    public Task<object> GetIndex(string symbol) => GetLatestAsync(Indexes, symbol);

    /// <summary>Index history</summary>
    /// <param name="symbol">Without the ^. Example: GSPC</param>
    [HttpGet("indexes/{symbol}/history")]
    public Task<object> GetIndexHistory(string symbol, DateOnly? from, DateOnly? to) =>
        GetHistoryAsync(Indexes, symbol, from, to);

    /// <summary>Metals</summary>
    [HttpGet("metals")]
    public Task<IEnumerable<object>> GetMetals() => GetLatestOfAllAsync(Metals);

    /// <summary>Metal</summary>
    /// <param name="metal">Example: gold</param>
    [HttpGet("metals/{metal}")]
    public Task<object> GetMetal(string metal) => GetLatestAsync(Metals, metal);

    /// <summary>Metal history</summary>
    /// <param name="metal">Example: gold</param>
    [HttpGet("metals/{metal}/history")]
    public Task<object> GetMetalHistory(string metal, DateOnly? from, DateOnly? to) =>
        GetHistoryAsync(Metals, metal, from, to);

    /// <summary>Stocks</summary>
    [HttpGet("stocks")]
    public Task<IEnumerable<object>> GetStocks() => GetLatestOfAllAsync(Stocks);

    /// <summary>Stock</summary>
    /// <param name="symbol">Example: NVDA</param>
    [HttpGet("stocks/{symbol}")]
    public Task<object> GetStock(string symbol) => GetLatestAsync(Stocks, symbol);

    /// <summary>Stock history</summary>
    /// <param name="symbol">Example: NVDA</param>
    [HttpGet("stocks/{symbol}/history")]
    public Task<object> GetStockHistory(string symbol, DateOnly? from, DateOnly? to) =>
        GetHistoryAsync(Stocks, symbol, from, to);

    /// <summary>ETFs</summary>
    [HttpGet("etfs")]
    public Task<IEnumerable<object>> GetEtfs() => GetLatestOfAllAsync(Etfs);

    /// <summary>ETF</summary>
    /// <param name="symbol">Example: VOO</param>
    [HttpGet("etfs/{symbol}")]
    public Task<object> GetEtf(string symbol) => GetLatestAsync(Etfs, symbol);

    /// <summary>ETF history</summary>
    /// <param name="symbol">Example: VOO</param>
    [HttpGet("etfs/{symbol}/history")]
    public Task<object> GetEtfHistory(string symbol, DateOnly? from, DateOnly? to) =>
        GetHistoryAsync(Etfs, symbol, from, to);

    /// <summary>Cryptocurrencies</summary>
    [HttpGet("crypto")]
    public Task<IEnumerable<object>> GetCrypto() => GetLatestOfAllAsync(Crypto);

    /// <summary>Cryptocurrency</summary>
    /// <param name="symbol">Example: BTC-USD</param>
    [HttpGet("crypto/{symbol}")]
    public Task<object> GetCryptoAsset(string symbol) => GetLatestAsync(Crypto, symbol);

    /// <summary>Cryptocurrency history</summary>
    /// <param name="symbol">Example: BTC-USD</param>
    [HttpGet("crypto/{symbol}/history")]
    public Task<object> GetCryptoHistory(string symbol, DateOnly? from, DateOnly? to) =>
        GetHistoryAsync(Crypto, symbol, from, to);

    private async Task<IEnumerable<object>> GetLatestOfAllAsync(AssetClass assetClass)
    {
        var entries = catalog.OfType(assetClass.AssetType).ToList();
        var latestBars = await latestPrices.GetAsync(entries.ConvertAll(entry => entry.Symbol));
        return entries.Select(entry =>
        {
            var answer = Describe(assetClass, entry);
            answer["latest"] = latestBars.TryGetValue(entry.Symbol, out var bar) ? bar : null;
            return answer;
        });
    }

    private async Task<object> GetLatestAsync(AssetClass assetClass, string code)
    {
        var entry = Find(assetClass, code);
        var answer = Describe(assetClass, entry);
        answer["latest"] = await latestPrices.GetAsync(entry.Symbol);
        return answer;
    }

    private async Task<object> GetHistoryAsync(AssetClass assetClass, string code, DateOnly? from, DateOnly? to)
    {
        ApiException.ThrowIfReversed(from, to);
        var entry = Find(assetClass, code);
        var history = await priceStore.GetHistoryAsync(entry.Symbol, from, to);
        var answer = Describe(assetClass, entry);
        answer["count"] = history.Count;
        answer["history"] = history;
        return answer;
    }

    private CatalogEntry Find(AssetClass assetClass, string code) =>
        catalog.OfType(assetClass.AssetType).FirstOrDefault(entry => assetClass.Matches(entry, code))
        ?? throw ApiException.NotFound($"{assetClass.Label} '{code}' not tracked.");

    private static Dictionary<string, object?> Describe(AssetClass assetClass, CatalogEntry entry)
    {
        var answer = new Dictionary<string, object?> { ["symbol"] = entry.Symbol, ["name"] = entry.Name };
        foreach (var field in assetClass.Fields)
            answer[field] = entry.Property(field);
        if (assetClass.Fields.Contains("display"))
            answer["display"] ??= entry.Symbol;
        return answer;
    }

    private static bool IsSame(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);
}
