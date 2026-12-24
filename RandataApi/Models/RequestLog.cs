namespace RandataApi.Models;

/// <summary>One answered request. The place is of the network of the visitor, and null when unknown.</summary>
public sealed record RequestLogEntry
{
    public DateTime RecordedAt { get; init; }
    public string Method { get; init; } = "";
    public string Path { get; init; } = "";
    public int StatusCode { get; init; }
    public long DurationMs { get; init; }

    /// <summary>The website that sent the request. Null for a program, or an address typed into a browser.</summary>
    public string? Source { get; init; }

    public string? UserAgent { get; init; }
    public string? ClientAddress { get; init; }
    public string? Country { get; init; }
    public string? Region { get; init; }
    public string? City { get; init; }
    public string? Organization { get; init; }
}

/// <summary>All requests of the same website or program from the same place.</summary>
public sealed record RequestSource
{
    public string? Source { get; init; }
    public string? UserAgent { get; init; }
    public string? Country { get; init; }
    public string? Region { get; init; }
    public string? City { get; init; }
    public string? Organization { get; init; }
    public long Requests { get; init; }
    public long Addresses { get; init; }
    public DateTime FirstAt { get; init; }
    public DateTime LastAt { get; init; }
}
