namespace RandataApi.Models;

/// <summary>One row of the file_storage table: a JSON document protected by a user name and password.</summary>
public sealed record StoredFile
{
    public string User { get; init; } = "";
    public string PassHash { get; init; } = "";
    public string Code { get; init; } = "";
    public string? JsonData { get; init; }
    public DateTime LastUpdated { get; init; }
}
