using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>
/// Decides whether a daily bar can be trusted. Used for new bars and for the audit of stored ones.
///
/// 1. Structure: open, high, low and close are positive and consistent with each other.
/// 2. Spikes: a close that jumps away and comes straight back is an error of the provider. Real moves stay
///    at their new level on the following days. A crash followed by a rebound also comes back, but the market
///    traded most of the way down and up again, while a wrong bar sits apart from its neighbours.
/// </summary>
public static class PriceValidation
{
    /// <summary>How many recent moves (close to close) tell whether a new move is abnormal.</summary>
    public const int RecentMovesWindow = 60;

    /// <summary>With fewer recent moves, only <see cref="HardMaxMove"/> makes a move abnormal.</summary>
    private const int MinRecentMoves = 20;

    /// <summary>A move above 80% is always abnormal.</summary>
    private const double HardMaxMove = 0.8;

    /// <summary>A move is abnormal beyond this many standard deviations of the recent moves...</summary>
    private const double MaxStandardDeviations = 8;

    /// <summary>...but never below 2%.</summary>
    private const double MinAbnormalMove = 0.02;

    /// <summary>A move over a weekend plus a holiday still counts as one daily move.</summary>
    private const int MaxDailyMoveGapDays = 4;

    /// <summary>How far open and close may lie outside low and high, relative to the price.</summary>
    private const double RangeTolerance = 0.005;

    /// <summary>Median absolute deviation times this estimates the standard deviation of normal data.</summary>
    private const double DeviationToStandardDeviation = 1.4826;

    /// <summary>
    /// A jump is connected to its neighbour bar when the price gap between them is at most this share of the
    /// jump: the market traded part of the way, so it is real. In 10 years of history of 262 assets, real crash
    /// and rebound days reach 0.68 at most and provider errors 0.85 at least.
    /// </summary>
    private const double ConnectedGapShare = 0.75;

    /// <summary>Whether open, high, low and close are positive and consistent with each other.</summary>
    public static bool IsValid(PriceBar bar)
    {
        if (bar is not { Open: { } open, High: { } high, Low: { } low, Close: { } close }) return false;
        return new[] { open, high, low, close }.All(price => double.IsFinite(price) && price > 0)
            && low <= high
            && IsInRange(open) && IsInRange(close);

        bool IsInRange(double price) => price >= low * (1 - RangeTolerance) && price <= high * (1 + RangeTolerance);
    }

    /// <summary>
    /// The dates of the spikes in valid bars of one symbol, oldest first. The last bar has no next bar that
    /// confirms it came back, so it is only a spike above <see cref="HardMaxMove"/>; the next night checks it again.
    /// </summary>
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

    /// <summary>Dates of stored bars of one symbol that are invalid or spikes, oldest first.</summary>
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

    /// <summary>Whether a move is far outside the recent behaviour of the asset. More days allow a larger move.</summary>
    private static bool IsAbnormal(double move, IReadOnlyCollection<double> recentMoves, int elapsedDays)
    {
        if (Math.Abs(move) > HardMaxMove) return true;
        if (recentMoves.Count < MinRecentMoves) return false;

        var typicalMove = Median(recentMoves);
        var deviation = Median(recentMoves.Select(recentMove => Math.Abs(recentMove - typicalMove)));
        var limit = Math.Max(MaxStandardDeviations * DeviationToStandardDeviation * deviation, MinAbnormalMove);
        return Math.Abs(move - typicalMove) > limit * Math.Sqrt(Math.Max(1, elapsedDays - 2));
    }

    /// <summary>How far a price lies outside the low-high range of a bar, relative to the price (0 inside it).</summary>
    private static double GapToRange(double price, PriceBar bar)
    {
        var low = Math.Min(bar.Low ?? bar.Close!.Value, bar.Close!.Value);
        var high = Math.Max(bar.High ?? bar.Close!.Value, bar.Close!.Value);
        return Math.Max(0, Math.Max(low - price, price - high)) / price;
    }

    private static double Move(PriceBar from, PriceBar to) => to.Close!.Value / from.Close!.Value - 1;

    private static int DaysBetween(PriceBar from, PriceBar to) => to.Date.DayNumber - from.Date.DayNumber;
}
