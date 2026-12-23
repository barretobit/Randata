using System.Text.Json.Serialization;

namespace RandataApi.Models;

/// <summary>The fields of a real-estate listing a user can fill in. All are optional.</summary>
public record HomeFields
{
    public string? Title { get; init; }
    public string? Street { get; init; }
    public string? Zip { get; init; }
    public string? City { get; init; }
    public string? Canton { get; init; }
    public double? Price { get; init; }
    public double? Size { get; init; }
    public double? Rooms { get; init; }
    public int? Built { get; init; }
    public int? Renovated { get; init; }
    public string? HouseType { get; init; }
    public int? Floor { get; init; }
    public string? Url { get; init; }
    public string? MainImage { get; init; }
    public string? Status { get; init; }
    public string? Notes { get; init; }
    public string? RealtorName { get; init; }
    public string? RealtorPhone { get; init; }
    public string? RealtorEmail { get; init; }
    public int? Garage { get; init; }
    public bool? GarageIncluded { get; init; }
    public double? GaragePrice { get; init; }
}

public sealed record NewHome : HomeFields
{
    [JsonRequired]
    public long UserId { get; init; }
}

/// <summary>One stored listing. Visits and Links are only filled in, and shown, for a single home.</summary>
public sealed record Home : HomeFields
{
    public long Id { get; init; }
    public long UserId { get; init; }
    public DateTime UpdatedAt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Visit>? Visits { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Link>? Links { get; init; }
}

public sealed record VisitFields(string? Date = null, string? Time = null);

public sealed record Visit
{
    public long Id { get; init; }
    public long HomeId { get; init; }
    public DateOnly? Date { get; init; }
    public TimeSpan? Time { get; init; }
}

public sealed record LinkFields(string? Title = null, string? Url = null);

public sealed record Link
{
    public long Id { get; init; }
    public long HomeId { get; init; }
    public string? Title { get; init; }
    public string? Url { get; init; }
}

public sealed record HomeUser
{
    public long Id { get; init; }
    public string Pass { get; init; } = "";
    public double? CombinedIncome { get; init; }
}
