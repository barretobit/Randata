using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

public sealed class JobLog(LogStore logStore, ILogger<JobLog> logger)
{
    private const string LoggerName = "ingestion";

    public Task InfoAsync(string message, string? symbol = null) =>
        WriteAsync(new ApiLogEntry("INFO", LoggerName, message) { Symbol = symbol, Success = true });

    public Task WarningAsync(string message, string? symbol = null) =>
        WriteAsync(new ApiLogEntry("WARNING", LoggerName, message) { Symbol = symbol });

    public Task ErrorAsync(string message, Exception error, string? symbol = null, TimeSpan? duration = null)
    {
        var errorText = $"{error.GetType().Name}: {error.Message}";
        return WriteAsync(new ApiLogEntry("ERROR", LoggerName, $"{message}: {errorText}")
        {
            Symbol = symbol,
            DurationMs = (long?)duration?.TotalMilliseconds,
            Exception = errorText,
        });
    }

    public Task WriteAsync(ApiLogEntry entry)
    {
        var level = entry.Level switch { "ERROR" => LogLevel.Error, "WARNING" => LogLevel.Warning, _ => LogLevel.Information };
        logger.Log(level, "{Message}", entry.Message);
        return logStore.AddAsync(entry);
    }
}
