using Dapper;
using RandataApi.Models;

namespace RandataApi.Data;

/// <summary>The api_logs table: what the ingestion jobs did. Older rows are deleted every night.</summary>
public sealed class LogStore(Database database, ILogger<LogStore> logger)
{
    public const int RetentionDays = 90;

    /// <summary>Adds one row. Never throws: a log that cannot be written must not stop a job.</summary>
    public async Task AddAsync(ApiLogEntry entry)
    {
        try
        {
            await using var connection = await database.OpenAsync();
            await connection.ExecuteAsync(
                """
                INSERT INTO api_logs (recorded_at, logger, level, message, symbol, duration_ms, rows_written, success, exception)
                VALUES (@now, @Logger, @Level, @Message, @Symbol, @DurationMs, @RowsWritten, @Success, @Exception)
                """,
                new
                {
                    now = DateTime.UtcNow,
                    entry.Logger, entry.Level, entry.Message, entry.Symbol,
                    entry.DurationMs, entry.RowsWritten, entry.Success, entry.Exception,
                });
        }
        catch (Exception error)
        {
            logger.LogWarning("Could not write to the api_logs table: {Error}", error.Message);
        }
    }

    /// <summary>The rows written since a moment (UTC), newest first.</summary>
    public async Task<List<ApiLogRow>> GetSinceAsync(DateTime start)
    {
        await using var connection = await database.OpenAsync();
        var rows = await connection.QueryAsync<ApiLogRow>(
            """
            SELECT id, recorded_at, logger, level, message, symbol, duration_ms, rows_written,
                   COALESCE(success, 0) AS success, exception
            FROM api_logs WHERE recorded_at >= @start ORDER BY recorded_at DESC
            """,
            new { start });
        return rows.AsList();
    }

    /// <summary>Deletes rows older than <see cref="RetentionDays"/>. Returns how many were removed.</summary>
    public async Task<int> DeleteOldAsync()
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteAsync(
            "DELETE FROM api_logs WHERE recorded_at < @start", new { start = DateTime.UtcNow.AddDays(-RetentionDays) });
    }
}
