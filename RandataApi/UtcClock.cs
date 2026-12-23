namespace RandataApi;

/// <summary>Every date and time of the API is UTC, whatever the time zone of the server.</summary>
public static class UtcClock
{
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
}
