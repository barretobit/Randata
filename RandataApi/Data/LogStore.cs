using Dapper;
using RandataApi.Models;

namespace RandataApi.Data;

public sealed class LogStore(Database database, ILogger<LogStore> logger)
{
    public const int RetentionDays = 90;

    // The first words of the rows that every ingestion writes. GetIngestionRunsAsync finds the runs by them.
    public const string IngestionStarted = "Daily ingestion started";
    public const string IngestionFinished = "Daily ingestion finished";

    /// <summary>Never throws: a log that cannot be written must not stop a job.</summary>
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

    public async Task<IngestionRuns> GetIngestionRunsAsync(DateTime start)
    {
        await using var connection = await database.OpenAsync();
        return await connection.QuerySingleAsync<IngestionRuns>(
            """
            SELECT COALESCE(SUM(message LIKE CONCAT(@IngestionStarted, '%')), 0) AS Started,
                   COALESCE(SUM(message LIKE CONCAT(@IngestionFinished, '%')), 0) AS Finished
            FROM api_logs WHERE recorded_at >= @start
            """,
            new { start, IngestionStarted, IngestionFinished });
    }

    public async Task<int> DeleteOldAsync()
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteAsync(
            "DELETE FROM api_logs WHERE recorded_at < @start", new { start = DateTime.UtcNow.AddDays(-RetentionDays) });
    }
}
