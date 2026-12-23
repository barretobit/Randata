using System.Runtime.CompilerServices;
using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

public sealed class PriceCache(PriceStore priceStore, IOptions<RandataOptions> options, ILogger<PriceCache> logger)
{
    private sealed record Snapshot(IReadOnlyDictionary<string, List<PriceBar>> Histories, DateTimeOffset? LoadedAt);

    // Replaced as a whole on every load, so a request never sees a half-loaded cache.
    private volatile Snapshot snapshot = new(new Dictionary<string, List<PriceBar>>(), null);

    public IReadOnlyDictionary<string, List<PriceBar>> Histories => snapshot.Histories;

    public DateTimeOffset? LoadedAt => snapshot.LoadedAt;

    public DateOnly WindowStart => UtcClock.Today.AddDays(-365 * options.Value.CacheHistoryYears);

    /// <summary>False when the database could not be read. The current prices then stay.</summary>
    public async Task<bool> LoadAsync()
    {
        try
        {
            var histories = new Dictionary<string, List<PriceBar>>();
            await foreach (var bar in priceStore.StreamBarsSinceAsync(WindowStart))
            {
                if (!histories.TryGetValue(bar.Symbol, out var history))
                    histories[bar.Symbol] = history = [];
                history.Add(bar.ToPriceBar());
            }
            Load(histories);
            logger.LogInformation("Cache loaded: {Symbols} symbols, {Rows} rows.", histories.Count, CountRows(histories));
            return true;
        }
        catch (Exception error)
        {
            logger.LogError("Failed to load the price cache: {Error}", error.Message);
            return false;
        }
    }

    public void Load(IReadOnlyDictionary<string, List<PriceBar>> histories) =>
        snapshot = new Snapshot(histories, DateTimeOffset.UtcNow);

    public object Status()
    {
        var (histories, loadedAt) = snapshot;
        return new { Symbols = histories.Count, TotalRows = CountRows(histories), LoadedAt = loadedAt };
    }

    public object Details()
    {
        var (histories, loadedAt) = snapshot;
        var totalRows = CountRows(histories);
        return new
        {
            LoadedAt = loadedAt,
            Symbols = histories.Count,
            TotalRows = totalRows,
            EstMemoryMb = Math.Round(totalRows * Unsafe.SizeOf<PriceBar>() / (1024.0 * 1024.0), 2),
            PerSymbol = histories.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => new
            {
                Symbol = entry.Key,
                Rows = entry.Value.Count,
                FirstDate = entry.Value[0].Date,
                LastDate = entry.Value[^1].Date,
            }),
        };
    }

    private static int CountRows(IReadOnlyDictionary<string, List<PriceBar>> histories) => histories.Values.Sum(history => history.Count);
}
