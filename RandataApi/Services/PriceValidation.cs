using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>
/// A spike is a close that jumps away and comes straight back without trades in between: an error of Yahoo.
/// A real crash with a rebound trades its way down and up again.
/// </summary>
public static class PriceValidation
{
    public const int RecentMovesWindow = 60;

    /// <summary>With fewer, only HardMaxMove applies.</summary>
    private const int MinRecentMoves = 20;

    private const double HardMaxMove = 0.8;

    private const double MaxStandardDeviations = 8;

    private const double MinAbnormalMove = 0.02;

    /// <summary>A move over a weekend plus a holiday still counts as a daily move.</summary>
    private const int MaxDailyMoveGapDays = 4;

    /// <summary>How far open and close may lie outside low and high.</summary>
    private const double RangeTolerance = 0.005;

    /// <summary>Median absolute deviation times this estimates the standard deviation.</summary>
    private const double DeviationToStandardDeviation = 1.4826;

    /// <summary>
    /// The largest price gap to the neighbour bar, as a share of the jump, that still counts as traded.
    /// In 10 years of 262 assets, real crashes reach 0.68 and errors start at 0.85.
    /// </summary>
    private const double ConnectedGapShare = 0.75;

    public static bool IsValid(PriceBar bar)
    {
        if (bar is not { Open: { } open, High: { } high, Low: { } low, Close: { } close }) return false;
        return new[] { open, high, low, close }.All(price => double.IsFinite(price) && price > 0)
            && low <= high
            && IsInRange(open) && IsInRange(close);

        bool IsInRange(double price) => price >= low * (1 - RangeTolerance) && price <= high * (1 + RangeTolerance);
    }

    /// <summary>The last bar has no next bar yet, so only HardMaxMove applies to it.</summary>
    public static HashSet<DateOnly> FindSpikes(IReadOnlyList<PriceBar> bars)
    {
        var spikes = new HashSet<DateOnly>();
        if (bars.Count == 0) return spikes;

        var recentMoves = new Queue<double>();
        var previous = bars[0];
        for (var index = 1; index < bars.Count; index++)
        {
            var bar = bars[index];
            var move = Move(previous, bar);
            var isSpike = index + 1 < bars.Count
                ? IsSpike(previous, bar, bars[index + 1], recentMoves)
                : Math.Abs(move) > HardMaxMove;
            if (isSpike)
            {
                spikes.Add(bar.Date);
                continue;
            }
            if (DaysBetween(previous, bar) <= MaxDailyMoveGapDays)
            {
                recentMoves.Enqueue(move);
                if (recentMoves.Count > RecentMovesWindow) recentMoves.Dequeue();
            }
            previous = bar;
        }
        return spikes;
    }

    public static List<DateOnly> FindSuspiciousDates(IReadOnlyCollection<PriceBar> bars)
    {
        var validBars = bars.Where(IsValid).ToList();
        var invalidDates = bars.Where(bar => !IsValid(bar)).Select(bar => bar.Date);
        return [.. invalidDates.Concat(FindSpikes(validBars)).Order()];
    }

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static bool IsSpike(PriceBar previous, PriceBar bar, PriceBar next, IReadOnlyCollection<double> recentMoves)
    {
        var moveIn = Move(previous, bar);
        var moveOut = Move(bar, next);
        var comesBack = Math.Abs(Move(previous, next)) < Math.Abs(moveIn) / 2;
        if (!comesBack
            || !IsAbnormal(moveIn, recentMoves, DaysBetween(previous, bar))
            || !IsAbnormal(moveOut, recentMoves, DaysBetween(bar, next)))
            return false;

        var tradedInto = GapToRange(previous.Close!.Value, bar) <= ConnectedGapShare * Math.Abs(moveIn);
        var tradedOutOf = GapToRange(bar.Close!.Value, next) <= ConnectedGapShare * Math.Abs(moveOut);
        return !(tradedInto && tradedOutOf);
    }

    /// <summary>More days allow a larger move.</summary>
    private static bool IsAbnormal(double move, IReadOnlyCollection<double> recentMoves, int elapsedDays)
    {
        if (Math.Abs(move) > HardMaxMove) return true;
        if (recentMoves.Count < MinRecentMoves) return false;

        var typicalMove = Median(recentMoves);
        var deviation = Median(recentMoves.Select(recentMove => Math.Abs(recentMove - typicalMove)));
        var limit = Math.Max(MaxStandardDeviations * DeviationToStandardDeviation * deviation, MinAbnormalMove);
        return Math.Abs(move - typicalMove) > limit * Math.Sqrt(Math.Max(1, elapsedDays - 2));
    }

    /// <summary>How far a price lies outside the low-high range of a bar, relative to the price.</summary>
    private static double GapToRange(double price, PriceBar bar)
    {
        var low = Math.Min(bar.Low ?? bar.Close!.Value, bar.Close!.Value);
        var high = Math.Max(bar.High ?? bar.Close!.Value, bar.Close!.Value);
        return Math.Max(0, Math.Max(low - price, price - high)) / price;
    }

    private static double Move(PriceBar from, PriceBar to) => to.Close!.Value / from.Close!.Value - 1;

    private static int DaysBetween(PriceBar from, PriceBar to) => to.Date.DayNumber - from.Date.DayNumber;
}
