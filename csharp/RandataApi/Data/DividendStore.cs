using Dapper;
using RandataApi.Models;

namespace RandataApi.Data;

/// <summary>The dividends table: cash dividends per share, by ex-dividend date.</summary>
public sealed class DividendStore(Database database)
{
    /// <summary>Every dividend from a date on, sorted by symbol then date.</summary>
    public async Task<List<Dividend>> GetSinceAsync(DateOnly start)
    {
        await using var connection = await database.OpenAsync();
        var rows = await connection.QueryAsync<Dividend>(
            "SELECT symbol, date, CAST(amount AS DOUBLE) AS amount FROM dividends WHERE date >= @start ORDER BY symbol, date",
            new { start });
        return rows.AsList();
    }

    /// <summary>Inserts dividends, replacing the ones already stored.</summary>
    public async Task SaveAsync(IReadOnlyCollection<Dividend> dividends)
    {
        if (dividends.Count == 0) return;
        await using var connection = await database.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(
            "INSERT INTO dividends (symbol, date, amount) VALUES (@Symbol, @Date, @Amount) ON DUPLICATE KEY UPDATE amount = VALUES(amount)",
            dividends, transaction);
        await transaction.CommitAsync();
    }

    /// <summary>Deletes the dividends before a date. Returns how many rows were removed.</summary>
    public async Task<int> DeleteBeforeAsync(DateOnly cutoff)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteAsync("DELETE FROM dividends WHERE date < @cutoff", new { cutoff });
    }
}
