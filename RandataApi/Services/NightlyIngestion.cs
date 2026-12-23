using Microsoft.Extensions.Options;
using RandataApi.Data;

namespace RandataApi.Services;

/// <summary>
/// Runs the ingestion every night. Instead of trusting a timer it asks api_logs whether the last planned run is done.
/// So a run that was missed, interrupted or failed is made up for as soon as the app runs again.
/// </summary>
public sealed class NightlyIngestion(
    BulkJobs bulkJobs, LogStore logStore, IOptions<RandataOptions> options, ILogger<NightlyIngestion> logger) : BackgroundService
{
    /// <summary>A run that makes the app crash must not start again forever.</summary>
    public const int MaxAttempts = 5;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.NightlyJobsEnabled)
        {
            logger.LogInformation("The nightly ingestion is off.");
            return;
        }

        DateTime? settledRun = null;
        while (true)
        {
            var plannedRun = LastPlannedRun(DateTime.UtcNow, options.Value.IngestionTimeUtc);
            if (settledRun != plannedRun && await RunIfMissingAsync(plannedRun)) settledRun = plannedRun;

            var untilNextRun = plannedRun.AddDays(1) - DateTime.UtcNow;
            await Task.Delay(TimeSpan.FromTicks(Math.Clamp(untilNextRun.Ticks, TimeSpan.TicksPerSecond, CheckInterval.Ticks)), stoppingToken);
        }
    }

    /// <summary>The latest moment, now or earlier, at which the ingestion should have started.</summary>
    public static DateTime LastPlannedRun(DateTime now, TimeOnly time)
    {
        var today = now.Date + time.ToTimeSpan();
        return today <= now ? today : today.AddDays(-1);
    }

    /// <summary>True when nothing is left to do for this planned run.</summary>
    public async Task<bool> RunIfMissingAsync(DateTime plannedRun)
    {
        try
        {
            var runs = await logStore.GetIngestionRunsAsync(plannedRun);
            if (runs.Finished > 0) return true;
            if (runs.Started >= MaxAttempts)
            {
                logger.LogError("The ingestion of {PlannedRun:yyyy-MM-dd HH:mm} UTC did not finish in {Attempts} attempts.", plannedRun, runs.Started);
                return true;
            }
            await bulkJobs.IngestDailyAsync();
            return true;
        }
        catch (JobAlreadyRunningException)
        {
            logger.LogInformation("The nightly ingestion waits for another job to finish.");
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("The nightly ingestion stopped because the app shuts down. The next start makes up for it.");
        }
        catch (Exception error)
        {
            logger.LogError(error, "The nightly ingestion failed.");
        }
        return false;
    }
}
