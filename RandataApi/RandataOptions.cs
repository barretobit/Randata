namespace RandataApi;

public sealed class RandataOptions
{
    public const string SectionName = "Randata";

    /// <summary>Empty: the admin endpoints are disabled.</summary>
    public string AdminKey { get; set; } = "";

    /// <summary>Off on a developer's computer, so it never writes to the live database at night.</summary>
    public bool NightlyJobsEnabled { get; set; } = true;

    /// <summary>After the US close, before midnight in Zürich: later, Yahoo's newest European bars fail the price check.</summary>
    public TimeOnly IngestionTimeUtc { get; set; } = new(21, 30);

    /// <summary>Late enough for the ingestion to have finished.</summary>
    public TimeOnly HistoryPurgeTimeUtc { get; set; } = new(23, 30);

    /// <summary>Kept in the database.</summary>
    public int HistoryYears { get; set; } = 10;

    /// <summary>Held in memory.</summary>
    public int CacheHistoryYears { get; set; } = 1;

    /// <summary>How late a stored history may start (weekends, holidays) and still count as complete.</summary>
    public int HistoryGraceDays { get; set; } = 14;

    /// <summary>Stored days downloaded again every night, for corrections.</summary>
    public int IngestionOverlapDays { get; set; } = 7;

    /// <summary>A longer hole between two bars is downloaded again. Crypto: any missing day.</summary>
    public int MarketGapDays { get; set; } = 14;

    /// <summary>Full downloads and audits are spread over this many nights.</summary>
    public int AuditCycleDays { get; set; } = 30;

    public int AuditMaxRangesPerNight { get; set; } = 50;

    /// <summary>Pauses between two Yahoo requests, so Yahoo does not block the server.</summary>
    public Pace IngestionPace { get; set; } = new() { DelaySeconds = 1, JitterSeconds = 0.5 };

    public Pace BackfillPace { get; set; } = new() { DelaySeconds = 2, JitterSeconds = 1 };

    public Pace SlowBackfillPace { get; set; } = new() { DelaySeconds = 12, JitterSeconds = 4, RetryBaseSeconds = 10 };

    public int YahooMaxRetries { get; set; } = 5;
}

public sealed class Pace
{
    public double DelaySeconds { get; set; }

    /// <summary>Random extra delay, up to this.</summary>
    public double JitterSeconds { get; set; }

    /// <summary>First wait after a rate limit. Doubles with every retry.</summary>
    public double RetryBaseSeconds { get; set; } = 4;

    public Task WaitAsync() => Task.Delay(TimeSpan.FromSeconds(DelaySeconds + Random.Shared.NextDouble() * JitterSeconds));
}
