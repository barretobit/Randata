using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>Runs the ingestion and the history purge once a day, at the times in the settings.</summary>
public sealed class NightlyJobs(
    BulkJobs bulkJobs, DataLoader dataLoader, LogStore logStore, IOptions<RandataOptions> options, ILogger<NightlyJobs> logger)
    : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.NightlyJobsEnabled)
        {
            logger.LogInformation("The nightly jobs are off.");
            return Task.CompletedTask;
        }
        return Task.WhenAll(
            RunDailyAsync("daily ingestion", options.Value.IngestionTimeUtc, IngestAsync, stoppingToken),
            RunDailyAsync("history purge", options.Value.HistoryPurgeTimeUtc, bulkJobs.PurgeOldHistoryAsync, stoppingToken));
    }

    /// <summary>The next moment, strictly after <paramref name="now"/>, that it is <paramref name="time"/> o'clock.</summary>
    public static DateTime NextRun(DateTime now, TimeOnly time)
    {
        var today = now.Date + time.ToTimeSpan();
        return today > now ? today : today.AddDays(1);
    }

    private async Task IngestAsync()
    {
        await bulkJobs.IngestDailyAsync();
        await dataLoader.LoadAsync();
    }

    private async Task RunDailyAsync(string jobName, TimeOnly timeUtc, Func<Task> job, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // One second late, so a timer that fires a moment early never runs the job twice.
            var nextRun = NextRun(DateTime.UtcNow, timeUtc);
            logger.LogInformation("Next {Job}: {NextRun:yyyy-MM-dd HH:mm} UTC.", jobName, nextRun);
            await Task.Delay(nextRun - DateTime.UtcNow + TimeSpan.FromSeconds(1), stoppingToken);
            try
            {
                await job();
            }
            catch (JobAlreadyRunningException)
            {
                var message = $"Scheduled {jobName} skipped: another ingestion or backfill job is still running.";
                logger.LogWarning("{Message}", message);
                await logStore.AddAsync(new ApiLogEntry("WARNING", "scheduler", message));
            }
            catch (Exception error)
            {
                logger.LogError(error, "Scheduled {Job} failed.", jobName);
            }
        }
    }
}
