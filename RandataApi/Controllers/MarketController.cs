using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

/// <summary>
/// Prices by kind of asset: the latest bar of all, the latest bar of one, the full history of one.
/// Prices are in the asset's "currency" as Yahoo names it; "GBp" is pence. The newest bar can still be in
/// progress: the next nightly run replaces it with the final one.
/// </summary>
[ApiController]
[Tags("Finance: market")]
[Route("finance")]
public sealed class MarketController(AssetCatalog catalog, PriceStore priceStore) : ControllerBase
{
    /// <summary>How one kind of asset is found from the URL, and which fields its answers have.</summary>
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

    /// <summary>Latest rate of every FX pair</summary>
    [HttpGet("fx/rates")]
    public Task<IEnumerable<object>> GetFxRates() => GetLatestOfAllAsync(Fx);

    /// <summary>Latest rate of one FX pair, for example EURUSD</summary>
    [HttpGet("fx/rates/{pair}")]
    public Task<object> GetFxRate(string pair) => GetLatestAsync(Fx, pair);

    /// <summary>Full history of one FX pair, for example EURUSD</summary>
    [HttpGet("fx/rates/{pair}/history")]
    public Task<object> GetFxHistory(string pair) => GetHistoryAsync(Fx, pair);

    /// <summary>Latest value of every index</summary>
    [HttpGet("indexes")]
    public Task<IEnumerable<object>> GetIndexes() => GetLatestOfAllAsync(Indexes);

    /// <summary>Latest value of one index, without the ^, for example GSPC</summary>
    [HttpGet("indexes/{symbol}")]
    public Task<object> GetIndex(string symbol) => GetLatestAsync(Indexes, symbol);

    /// <summary>Full history of one index, without the ^, for example GSPC</summary>
    [HttpGet("indexes/{symbol}/history")]
    public Task<object> GetIndexHistory(string symbol) => GetHistoryAsync(Indexes, symbol);

    /// <summary>Latest price of every precious metal</summary>
    [HttpGet("metals")]
    public Task<IEnumerable<object>> GetMetals() => GetLatestOfAllAsync(Metals);

    /// <summary>Latest price of one precious metal, by name, for example gold</summary>
    [HttpGet("metals/{metal}")]
    public Task<object> GetMetal(string metal) => GetLatestAsync(Metals, metal);

    /// <summary>Full history of one precious metal, by name, for example gold</summary>
    [HttpGet("metals/{metal}/history")]
    public Task<object> GetMetalHistory(string metal) => GetHistoryAsync(Metals, metal);

    /// <summary>Latest price of every stock</summary>
    [HttpGet("stocks")]
    public Task<IEnumerable<object>> GetStocks() => GetLatestOfAllAsync(Stocks);

    /// <summary>Latest price of one stock, for example NVDA</summary>
    [HttpGet("stocks/{symbol}")]
    public Task<object> GetStock(string symbol) => GetLatestAsync(Stocks, symbol);

    /// <summary>Full history of one stock, for example NVDA</summary>
    [HttpGet("stocks/{symbol}/history")]
    public Task<object> GetStockHistory(string symbol) => GetHistoryAsync(Stocks, symbol);

    /// <summary>Latest price of every ETF</summary>
    [HttpGet("etfs")]
    public Task<IEnumerable<object>> GetEtfs() => GetLatestOfAllAsync(Etfs);

    /// <summary>Latest price of one ETF, for example VOO</summary>
    [HttpGet("etfs/{symbol}")]
    public Task<object> GetEtf(string symbol) => GetLatestAsync(Etfs, symbol);

    /// <summary>Full history of one ETF, for example VOO</summary>
    [HttpGet("etfs/{symbol}/history")]
    public Task<object> GetEtfHistory(string symbol) => GetHistoryAsync(Etfs, symbol);

    /// <summary>Latest price of every cryptocurrency</summary>
    [HttpGet("crypto")]
    public Task<IEnumerable<object>> GetCrypto() => GetLatestOfAllAsync(Crypto);

    /// <summary>Latest price of one cryptocurrency, for example BTC-USD</summary>
    [HttpGet("crypto/{symbol}")]
    public Task<object> GetCryptoAsset(string symbol) => GetLatestAsync(Crypto, symbol);

    /// <summary>Full history of one cryptocurrency, for example BTC-USD</summary>
    [HttpGet("crypto/{symbol}/history")]
    public Task<object> GetCryptoHistory(string symbol) => GetHistoryAsync(Crypto, symbol);

    private async Task<IEnumerable<object>> GetLatestOfAllAsync(AssetClass assetClass)
    {
        var entries = catalog.OfType(assetClass.AssetType).ToList();
        var latestBars = await priceStore.GetLatestBarsAsync(entries.ConvertAll(entry => entry.Symbol));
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
        answer["latest"] = await priceStore.GetLatestBarAsync(entry.Symbol);
        return answer;
    }

    private async Task<object> GetHistoryAsync(AssetClass assetClass, string code)
    {
        var entry = Find(assetClass, code);
        var history = await priceStore.GetHistoryAsync(entry.Symbol);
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
