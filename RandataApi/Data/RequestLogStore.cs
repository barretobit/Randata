using Dapper;
using RandataApi.Models;

namespace RandataApi.Data;

public sealed class RequestLogStore(Database database)
{
    public const int RetentionDays = 90;

    private const int MaxSources = 500;

    private const string Columns =
        "recorded_at, method, path, status_code, duration_ms, source, user_agent, client_address, country, region, city, organization";

    public async Task AddAsync(IReadOnlyCollection<RequestLogEntry> entries)
    {
        await using var connection = await database.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(
            $"""
            INSERT INTO request_logs ({Columns})
            VALUES (@RecordedAt, @Method, @Path, @StatusCode, @DurationMs, @Source, @UserAgent, @ClientAddress,
                    @Country, @Region, @City, @Organization)
            """,
            entries, transaction);
        await transaction.CommitAsync();
    }

    public async Task<int> CountSinceAsync(DateTime start)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM request_logs WHERE recorded_at >= @start", new { start });
    }

    /// <summary>Newest first.</summary>
    public async Task<List<RequestLogEntry>> GetNewestAsync(int limit)
    {
        await using var connection = await database.OpenAsync();
        var rows = await connection.QueryAsync<RequestLogEntry>(
            $"SELECT {Columns} FROM request_logs ORDER BY id DESC LIMIT @limit", new { limit });
        return rows.AsList();
    }

    /// <summary>The most active first.</summary>
    public async Task<List<RequestSource>> GetSourcesAsync(DateTime start)
    {
        await using var connection = await database.OpenAsync();
        var rows = await connection.QueryAsync<RequestSource>(
            """
            SELECT source, user_agent, country, region, city, organization,
                   COUNT(*) AS requests, COUNT(DISTINCT client_address) AS addresses,
                   MIN(recorded_at) AS first_at, MAX(recorded_at) AS last_at
            FROM request_logs WHERE recorded_at >= @start
            GROUP BY source, user_agent, country, region, city, organization
            ORDER BY requests DESC, last_at DESC LIMIT @MaxSources
            """,
            new { start, MaxSources });
        return rows.AsList();
    }

    public async Task<int> DeleteOldAsync()
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteAsync(
            "DELETE FROM request_logs WHERE recorded_at < @start", new { start = DateTime.UtcNow.AddDays(-RetentionDays) });
    }
}
