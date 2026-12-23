using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>
/// The newest bar of a symbol, from memory, so it is also there while the database is not.
/// Only a symbol without any bar in the last year is looked up in the database.
/// </summary>
public sealed class LatestPrices(PriceCache priceCache, PriceStore priceStore)
{
    public async Task<PriceBar?> GetAsync(string symbol) =>
        priceCache.Histories.TryGetValue(symbol, out var history) ? history[^1] : await priceStore.GetLatestBarAsync(symbol);

    public async Task<Dictionary<string, PriceBar>> GetAsync(IReadOnlyCollection<string> symbols)
    {
        var histories = priceCache.Histories;
        var bars = await priceStore.GetLatestBarsAsync(symbols.Where(symbol => !histories.ContainsKey(symbol)).ToList());
        foreach (var symbol in symbols)
            if (histories.TryGetValue(symbol, out var history))
                bars[symbol] = history[^1];
        return bars;
    }
}
