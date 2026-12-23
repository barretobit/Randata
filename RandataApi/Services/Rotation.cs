namespace RandataApi.Services;

/// <summary>Spreads work over many nights: every key gets one fixed night per cycle.</summary>
public static class Rotation
{
    public static bool IsDue(string key, DateOnly today, int cycleDays) =>
        StableHash(key) % (uint)cycleDays == (uint)today.DayNumber % (uint)cycleDays;

    // string.GetHashCode() changes with every start of the process, so it cannot be used here.
    private static uint StableHash(string text) =>
        text.Aggregate(17u, (hash, character) => unchecked(hash * 31 + character));
}
