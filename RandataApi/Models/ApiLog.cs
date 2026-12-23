namespace RandataApi.Models;

/// <summary>One row to add to the api_logs table.</summary>
public sealed record ApiLogEntry(string Level, string Logger, string Message)
{
    public string? Symbol { get; init; }
    public long? DurationMs { get; init; }
    public int? RowsWritten { get; init; }
    public bool Success { get; init; }
    public string? Exception { get; init; }
}

/// <summary>One stored row of the api_logs table, as the log endpoints show it.</summary>
public sealed record ApiLogRow
{
    public long Id { get; init; }
    public DateTime RecordedAt { get; init; }
    public string? Logger { get; init; }
    public string? Level { get; init; }
    public string? Message { get; init; }
    public string? Symbol { get; init; }
    public long? DurationMs { get; init; }
    public long? RowsWritten { get; init; }
    public bool Success { get; init; }
    public string? Exception { get; init; }
}
