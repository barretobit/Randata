using System.ComponentModel.DataAnnotations;

namespace RandataApi;

/// <summary>Checked at startup: with a wrong value, such as HistoryYears = 0, the purge would delete every price.</summary>
public sealed class RandataOptions
{
    public const string SectionName = "Randata";

    /// <summary>Empty: the admin endpoints are disabled.</summary>
    public string AdminKey { get; set; } = "";

    /// <summary>Off on a developer's computer, so it never writes to the live database at night.</summary>
    public bool NightlyJobsEnabled { get; set; } = true;

    /// <summary>After the US close, before midnight in Zürich: later, Yahoo has no close for the newest European bars.</summary>
    public TimeOnly IngestionTimeUtc { get; set; } = new(21, 30);

    /// <summary>Kept in the database.</summary>
    [Range(1, 100)]
    public int HistoryYears { get; set; } = 10;

    /// <summary>Held in memory.</summary>
    [Range(1, 10)]
    public int CacheHistoryYears { get; set; } = 1;

    /// <summary>How late a stored history may start (weekends, holidays) and still count as complete.</summary>
    [Range(0, 365)]
    public int HistoryGraceDays { get; set; } = 14;

    /// <summary>Stored days downloaded again every night, for corrections.</summary>
    [Range(1, 365)]
    public int IngestionOverlapDays { get; set; } = 7;

    /// <summary>Every symbol gets a full download once in this many nights.</summary>
    [Range(1, 365)]
    public int FullDownloadCycleDays { get; set; } = 30;

    /// <summary>Pauses between two Yahoo requests, so Yahoo does not block the server.</summary>
    public Pace IngestionPace { get; set; } = new() { DelaySeconds = 1, JitterSeconds = 0.5 };

    public Pace BackfillPace { get; set; } = new() { DelaySeconds = 2, JitterSeconds = 1 };

    [Range(0, 10)]
    public int YahooMaxRetries { get; set; } = 5;

    /// <summary>First wait before a retry. Doubles with every retry.</summary>
    [Range(0, 60)]
    public double YahooRetrySeconds { get; set; } = 4;

    /// <summary>What one visitor may read. LibertyFinance sends about one request per asset of a portfolio when it starts.</summary>
    [Range(1, 100_000)]
    public int RequestsPerMinute { get; set; } = 300;

    /// <summary>What one visitor may send to change something.</summary>
    [Range(1, 100_000)]
    public int ChangesPerMinute { get; set; } = 30;

    /// <summary>Rows of request_logs per day (UTC). So a flood of requests never fills the database.</summary>
    [Range(0, 1_000_000)]
    public int RequestLogRowsPerDay { get; set; } = 10_000;

    /// <summary>Whether ipwho.is is asked for the place of a visitor. It gets the network, not the full address.</summary>
    public bool VisitorLocationsEnabled { get; set; } = true;
}

public sealed class Pace
{
    public double DelaySeconds { get; set; }

    /// <summary>Random extra delay, up to this.</summary>
    public double JitterSeconds { get; set; }

    public Task WaitAsync(CancellationToken cancellationToken) =>
        Task.Delay(TimeSpan.FromSeconds(DelaySeconds + Random.Shared.NextDouble() * JitterSeconds), cancellationToken);
}
