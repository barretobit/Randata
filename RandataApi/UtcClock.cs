namespace RandataApi;

public static class UtcClock
{
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
}
