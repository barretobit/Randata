using System.Data.Common;
using Dapper;
using RandataApi.Models;

namespace RandataApi.Data;

/// <summary>The daily_prices table: one row per symbol and day.</summary>
public sealed class PriceStore(Database database)
{
    private const string BarColumns = "symbol, date, open, high, low, close, volume";

    // Rows sent per INSERT statement: ten years of one symbol take two or three round trips.
    private const int RowsPerInsert = 1000;

    // ---- Reads for the public endpoints

    public async Task<PriceBar?> GetLatestBarAsync(string symbol)
    {
        var bars = await ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE symbol = @symbol ORDER BY date DESC LIMIT 1", new { symbol });
        return bars.Count > 0 ? bars[0].ToPriceBar() : null;
    }

    /// <summary>The newest bar of each symbol, in one query.</summary>
    public async Task<Dictionary<string, PriceBar>> GetLatestBarsAsync(IReadOnlyCollection<string> symbols)
    {
        if (symbols.Count == 0) return [];
        var bars = await ReadBarsAsync(
            """
            SELECT p.symbol, p.date, p.open, p.high, p.low, p.close, p.volume
            FROM daily_prices p
            JOIN (SELECT symbol, MAX(date) AS max_date FROM daily_prices WHERE symbol IN @symbols GROUP BY symbol) newest
              ON p.symbol = newest.symbol AND p.date = newest.max_date
            """,
            new { symbols });
        return bars.ToDictionary(bar => bar.Symbol, bar => bar.ToPriceBar());
    }

    /// <summary>Every bar of one symbol, oldest first.</summary>
    public async Task<List<PriceBar>> GetHistoryAsync(string symbol)
    {
        var bars = await ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE symbol = @symbol ORDER BY date", new { symbol });
        return bars.ConvertAll(bar => bar.ToPriceBar());
    }

    /// <summary>Bars of every symbol between two inclusive dates, sorted by symbol then date.</summary>
    public Task<List<SymbolPriceBar>> GetBarsBetweenAsync(DateOnly from, DateOnly to, int limit) =>
        ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE date BETWEEN @from AND @to ORDER BY symbol, date LIMIT @limit",
            new { from, to, limit });

    /// <summary>Every bar of every symbol, sorted by symbol then date, read row by row so they never sit in memory at once.</summary>
    public IAsyncEnumerable<SymbolPriceBar> StreamAllBarsAsync(int limit) =>
        StreamBarsAsync($"SELECT {BarColumns} FROM daily_prices ORDER BY symbol, date LIMIT @limit", new { limit });

    /// <summary>Bars of every symbol from a date on, sorted by symbol then date.</summary>
    public IAsyncEnumerable<SymbolPriceBar> StreamBarsSinceAsync(DateOnly start) =>
        StreamBarsAsync($"SELECT {BarColumns} FROM daily_prices WHERE date >= @start ORDER BY symbol, date", new { start });

    /// <summary>First and last stored day of every symbol, sorted by symbol.</summary>
    public async Task<List<HistoryCoverage>> GetCoverageAsync()
    {
        await using var connection = await database.OpenAsync();
        var rows = await connection.QueryAsync<HistoryCoverage>(
            "SELECT symbol, MIN(date) AS FirstDate, MAX(date) AS LastDate FROM daily_prices GROUP BY symbol ORDER BY symbol");
        return rows.AsList();
    }

    // ---- Reads and writes for the ingestion

    public async Task<DateOnly?> GetLatestDateAsync(string symbol)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteScalarAsync<DateOnly?>(
            "SELECT MAX(date) FROM daily_prices WHERE symbol = @symbol", new { symbol });
    }

    /// <summary>Up to <paramref name="limit"/> bars with a close before a date, oldest first.</summary>
    public async Task<List<PriceBar>> GetBarsBeforeAsync(string symbol, DateOnly before, int limit)
    {
        var bars = await ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE symbol = @symbol AND date < @before AND close > 0 ORDER BY date DESC LIMIT @limit",
            new { symbol, before, limit });
        bars.Reverse();
        return bars.ConvertAll(bar => bar.ToPriceBar());
    }

    /// <summary>The first bar with a close after a date, or null.</summary>
    public async Task<PriceBar?> GetNextBarAfterAsync(string symbol, DateOnly after)
    {
        var bars = await ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE symbol = @symbol AND date > @after AND close > 0 ORDER BY date LIMIT 1",
            new { symbol, after });
        return bars.Count > 0 ? bars[0].ToPriceBar() : null;
    }

    /// <summary>Bars of one symbol from a date on, oldest first.</summary>
    public async Task<List<PriceBar>> GetBarsFromAsync(string symbol, DateOnly start)
    {
        var bars = await ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE symbol = @symbol AND date >= @start ORDER BY date", new { symbol, start });
        return bars.ConvertAll(bar => bar.ToPriceBar());
    }

    /// <summary>Long gaps between stored bars. Weekends and holidays are allowed, except for crypto, which trades every day.</summary>
    public async Task<List<HistoryGap>> GetHistoryGapsAsync(int marketGapDays)
    {
        await using var connection = await database.OpenAsync();
        var rows = await connection.QueryAsync<HistoryGap>(
            """
            SELECT gaps.symbol, DATE_ADD(gaps.previous_date, INTERVAL 1 DAY) AS Start, gaps.next_date AS End
            FROM (
                SELECT symbol, date AS previous_date, LEAD(date) OVER (PARTITION BY symbol ORDER BY date) AS next_date
                FROM daily_prices
            ) gaps
            LEFT JOIN assets a ON a.symbol = gaps.symbol
            WHERE gaps.next_date IS NOT NULL
              AND DATEDIFF(gaps.next_date, gaps.previous_date) > CASE WHEN a.asset_type = 'crypto' THEN 1 ELSE @marketGapDays END
            ORDER BY gaps.symbol, gaps.previous_date
            """,
            new { marketGapDays });
        return rows.AsList();
    }

    /// <summary>Inserts the bars of one symbol, replacing the days that are already stored.</summary>
    public async Task SaveBarsAsync(string symbol, IReadOnlyCollection<PriceBar> bars)
    {
        if (bars.Count == 0) return;
        await using var connection = await database.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var chunk in bars.Chunk(RowsPerInsert))
        {
            var parameters = new DynamicParameters(new { symbol });
            var rows = new List<string>(chunk.Length);
            foreach (var bar in chunk)
            {
                var row = rows.Count;
                parameters.Add($"date{row}", bar.Date);
                parameters.Add($"open{row}", bar.Open);
                parameters.Add($"high{row}", bar.High);
                parameters.Add($"low{row}", bar.Low);
                parameters.Add($"close{row}", bar.Close);
                parameters.Add($"volume{row}", bar.Volume);
                rows.Add($"(@symbol, @date{row}, @open{row}, @high{row}, @low{row}, @close{row}, @volume{row})");
            }
            await connection.ExecuteAsync(
                $"""
                INSERT INTO daily_prices ({BarColumns}) VALUES {string.Join(", ", rows)}
                ON DUPLICATE KEY UPDATE open = VALUES(open), high = VALUES(high), low = VALUES(low),
                                        close = VALUES(close), volume = VALUES(volume)
                """,
                parameters, transaction);
        }
        await transaction.CommitAsync();
    }

    /// <summary>Deletes one symbol's bars on the given dates. Returns how many rows were removed.</summary>
    public async Task<int> DeleteBarsAsync(string symbol, IReadOnlyCollection<DateOnly> dates)
    {
        if (dates.Count == 0) return 0;
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteAsync(
            "DELETE FROM daily_prices WHERE symbol = @symbol AND date IN @dates", new { symbol, dates });
    }

    /// <summary>Deletes every symbol's bars before a date. Returns how many rows were removed.</summary>
    public async Task<int> DeleteBarsBeforeAsync(DateOnly cutoff)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteAsync("DELETE FROM daily_prices WHERE date < @cutoff", new { cutoff });
    }

    // ---- Reading rows

    private async Task<List<SymbolPriceBar>> ReadBarsAsync(string sql, object parameters)
    {
        var bars = new List<SymbolPriceBar>();
        await foreach (var bar in StreamBarsAsync(sql, parameters))
            bars.Add(bar);
        return bars;
    }

    private async IAsyncEnumerable<SymbolPriceBar> StreamBarsAsync(string sql, object parameters)
    {
        await using var connection = await database.OpenAsync();
        await using var reader = await connection.ExecuteReaderAsync(sql, parameters);
        while (await reader.ReadAsync())
            yield return ReadBar(reader);
    }

    /// <summary>Reads the columns of <see cref="BarColumns"/>, in that order.</summary>
    private static SymbolPriceBar ReadBar(DbDataReader reader)
    {
        return new SymbolPriceBar(
            reader.GetString(0), reader.GetFieldValue<DateOnly>(1),
            Price(2), Price(3), Price(4), Price(5),
            reader.IsDBNull(6) ? null : reader.GetInt64(6));

        double? Price(int column) => reader.IsDBNull(column) ? null : (double)reader.GetDecimal(column);
    }
}
