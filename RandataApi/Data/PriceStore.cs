using System.Data.Common;
using System.Runtime.CompilerServices;
using Dapper;
using RandataApi.Models;

namespace RandataApi.Data;

public sealed class PriceStore(Database database)
{
    private const string BarColumns = "symbol, date, open, high, low, close, real_close, volume";

    /// <summary>With 1000, a full download of every symbol takes 50 MB more memory: long SQL texts are freed late.</summary>
    private const int RowsPerInsert = 250;

    public async Task<PriceBar?> GetLatestBarAsync(string symbol)
    {
        var bars = await ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE symbol = @symbol ORDER BY date DESC LIMIT 1", new { symbol });
        return bars.Count > 0 ? bars[0].ToPriceBar() : null;
    }

    public async Task<Dictionary<string, PriceBar>> GetLatestBarsAsync(IReadOnlyCollection<string> symbols)
    {
        if (symbols.Count == 0) return [];
        var bars = await ReadBarsAsync(
            $"""
            SELECT {BarColumns} FROM daily_prices
            JOIN (SELECT symbol, MAX(date) AS date FROM daily_prices WHERE symbol IN @symbols GROUP BY symbol) newest
            USING (symbol, date)
            """,
            new { symbols });
        return bars.ToDictionary(bar => bar.Symbol, bar => bar.ToPriceBar());
    }

    /// <summary>Oldest first, both days included. Without them: the full history.</summary>
    public async Task<List<PriceBar>> GetHistoryAsync(string symbol, DateOnly? from = null, DateOnly? to = null)
    {
        var bars = await ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE symbol = @symbol AND date BETWEEN @from AND @to ORDER BY date",
            new { symbol, from = from ?? DateOnly.MinValue, to = to ?? DateOnly.MaxValue });
        return bars.ConvertAll(bar => bar.ToPriceBar());
    }

    public Task<List<SymbolPriceBar>> GetBarsBetweenAsync(DateOnly from, DateOnly to, int limit) =>
        ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE date BETWEEN @from AND @to ORDER BY symbol, date LIMIT @limit",
            new { from, to, limit });

    public IAsyncEnumerable<SymbolPriceBar> StreamYearAsync(int year) =>
        StreamBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE date BETWEEN @from AND @to ORDER BY symbol, date",
            new { from = new DateOnly(year, 1, 1), to = new DateOnly(year, 12, 31) });

    /// <summary>Row by row, so the whole table is never in memory.</summary>
    public IAsyncEnumerable<SymbolPriceBar> StreamAllBarsAsync(int limit) =>
        StreamBarsAsync($"SELECT {BarColumns} FROM daily_prices ORDER BY symbol, date LIMIT @limit", new { limit });

    public IAsyncEnumerable<SymbolPriceBar> StreamBarsSinceAsync(DateOnly start) =>
        StreamBarsAsync($"SELECT {BarColumns} FROM daily_prices WHERE date >= @start ORDER BY symbol, date", new { start });

    public async Task<List<HistoryCoverage>> GetCoverageAsync()
    {
        await using var connection = await database.OpenAsync();
        var rows = await connection.QueryAsync<HistoryCoverage>(
            "SELECT symbol, MIN(date) AS FirstDate, MAX(date) AS LastDate FROM daily_prices GROUP BY symbol ORDER BY symbol");
        return rows.AsList();
    }

    public async Task<List<string>> GetSymbolsWithoutRealCloseAsync()
    {
        await using var connection = await database.OpenAsync();
        return (await connection.QueryAsync<string>("SELECT DISTINCT symbol FROM daily_prices WHERE real_close IS NULL")).AsList();
    }

    public async Task<DateOnly?> GetLatestDateAsync(string symbol)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteScalarAsync<DateOnly?>(
            "SELECT MAX(date) FROM daily_prices WHERE symbol = @symbol", new { symbol });
    }

    /// <summary>The last bars before a date, oldest first.</summary>
    public async Task<List<PriceBar>> GetBarsBeforeAsync(string symbol, DateOnly before, int limit)
    {
        var bars = await ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE symbol = @symbol AND date < @before AND close > 0 ORDER BY date DESC LIMIT @limit",
            new { symbol, before, limit });
        bars.Reverse();
        return bars.ConvertAll(bar => bar.ToPriceBar());
    }

    public async Task<PriceBar?> GetNextBarAfterAsync(string symbol, DateOnly after)
    {
        var bars = await ReadBarsAsync(
            $"SELECT {BarColumns} FROM daily_prices WHERE symbol = @symbol AND date > @after AND close > 0 ORDER BY date LIMIT 1",
            new { symbol, after });
        return bars.Count > 0 ? bars[0].ToPriceBar() : null;
    }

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
                parameters.Add($"realClose{row}", bar.RealClose);
                parameters.Add($"volume{row}", bar.Volume);
                rows.Add($"(@symbol, @date{row}, @open{row}, @high{row}, @low{row}, @close{row}, @realClose{row}, @volume{row})");
            }
            // Not cached: Dapper would keep one long SQL text for every number of rows.
            await connection.ExecuteAsync(new CommandDefinition(
                $"""
                INSERT INTO daily_prices ({BarColumns}) VALUES {string.Join(", ", rows)}
                ON DUPLICATE KEY UPDATE open = VALUES(open), high = VALUES(high), low = VALUES(low),
                                        close = VALUES(close), real_close = VALUES(real_close), volume = VALUES(volume)
                """,
                parameters, transaction, flags: CommandFlags.NoCache));
        }
        await transaction.CommitAsync();
    }

    public async Task<int> DeleteBarsAsync(string symbol, IReadOnlyCollection<DateOnly> dates)
    {
        if (dates.Count == 0) return 0;
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteAsync(
            "DELETE FROM daily_prices WHERE symbol = @symbol AND date IN @dates", new { symbol, dates });
    }

    public async Task<int> DeleteBarsBeforeAsync(DateOnly cutoff)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteAsync("DELETE FROM daily_prices WHERE date < @cutoff", new { cutoff });
    }

    private async Task<List<SymbolPriceBar>> ReadBarsAsync(string sql, object parameters)
    {
        var bars = new List<SymbolPriceBar>();
        await foreach (var bar in StreamBarsAsync(sql, parameters))
            bars.Add(bar);
        return bars;
    }

    private async IAsyncEnumerable<SymbolPriceBar> StreamBarsAsync(
        string sql, object parameters, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync();
        await using var reader = await connection.ExecuteReaderAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
        while (await reader.ReadAsync(cancellationToken))
            yield return ReadBar(reader);
    }

    // Reads by position: same order as BarColumns.
    private static SymbolPriceBar ReadBar(DbDataReader reader) => new(
        reader.GetString(0), reader.GetFieldValue<DateOnly>(1),
        reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5),
        reader.IsDBNull(6) ? null : reader.GetDouble(6),
        reader.GetInt64(7));
}
