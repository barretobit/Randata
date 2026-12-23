namespace RandataApi;

/// <summary>
/// Settings of the "Randata" section in appsettings*.json. The defaults are the values the API
/// runs with, so the section only needs the ones that differ.
/// </summary>
public sealed class RandataOptions
{
    public const string SectionName = "Randata";

    /// <summary>Value of the X-Admin-Key header. Empty: every admin endpoint is disabled.</summary>
    public string AdminKey { get; set; } = "";

    /// <summary>Off on a developer's computer, so it never writes to the live database at night.</summary>
    public bool NightlyJobsEnabled { get; set; } = true;

    /// <summary>
    /// After the US close and before midnight in Zürich and Frankfurt. After that midnight, Yahoo's newest
    /// daily bar of the European exchanges fails the price check and is only stored a night later.
    /// </summary>
    public TimeOnly IngestionTimeUtc { get; set; } = new(21, 30);

    /// <summary>Late enough for the ingestion and its cache reload to have finished.</summary>
    public TimeOnly HistoryPurgeTimeUtc { get; set; } = new(23, 30);

    /// <summary>Years of daily history kept in the database.</summary>
    public int HistoryYears { get; set; } = 10;

    /// <summary>Years of daily history held in memory. More years need more of the host's small memory.</summary>
    public int CacheHistoryYears { get; set; } = 1;

    /// <summary>How late (weekends, holidays) an asset's stored history may start and still count as complete.</summary>
    public int HistoryGraceDays { get; set; } = 14;

    /// <summary>Stored days fetched again every night, for late bars and corrections.</summary>
    public int IngestionOverlapDays { get; set; } = 7;

    /// <summary>A longer hole between two stored bars is fetched again (crypto: any missing day).</summary>
    public int MarketGapDays { get; set; } = 14;

    /// <summary>Full-history checks are spread over this many nights.</summary>
    public int AuditCycleDays { get; set; } = 30;

    public int AuditMaxRangesPerNight { get; set; } = 50;

    /// <summary>Pauses between two Yahoo requests of one job, so Yahoo does not block the server.</summary>
    public Pace IngestionPace { get; set; } = new() { DelaySeconds = 1, JitterSeconds = 0.5 };

    public Pace BackfillPace { get; set; } = new() { DelaySeconds = 2, JitterSeconds = 1 };

    public Pace SlowBackfillPace { get; set; } = new() { DelaySeconds = 12, JitterSeconds = 4, RetryBaseSeconds = 10 };

    public int YahooMaxRetries { get; set; } = 5;
}

/// <summary>How fast a job may call Yahoo.</summary>
public sealed class Pace
{
    public double DelaySeconds { get; set; }

    /// <summary>Random extra delay, from zero up to this.</summary>
    public double JitterSeconds { get; set; }

    /// <summary>First wait after a rate limit answer. Doubles with every retry.</summary>
    public double RetryBaseSeconds { get; set; } = 4;

    public Task WaitAsync() => Task.Delay(TimeSpan.FromSeconds(DelaySeconds + Random.Shared.NextDouble() * JitterSeconds));
}
