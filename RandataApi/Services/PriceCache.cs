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

    public bool IsLoaded => LoadedAt is not null;

    public DateTimeOffset? LoadedAt => snapshot.LoadedAt;

    /// <summary>By symbol, oldest bar first, never an empty list. Upper and lower case do not matter in a symbol.</summary>
    public IReadOnlyDictionary<string, List<PriceBar>> Histories
    {
        get
        {
            var (histories, loadedAt) = snapshot;
            // An empty answer would look as if there were no prices.
            return loadedAt is null ? throw new DatabaseUnavailableException("The prices are not loaded yet.") : histories;
        }
    }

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
        snapshot = new Snapshot(new Dictionary<string, List<PriceBar>>(histories, StringComparer.OrdinalIgnoreCase), DateTimeOffset.UtcNow);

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
