using Microsoft.Extensions.Options;
using RandataApi.Data;

namespace RandataApi.Services;

public sealed record AuditResult(int Repaired, int Unresolved, int Deferred);

/// <summary>
/// Looks for wrong bars that are already stored and replaces them when Yahoo now has good ones.
/// Every suspicious range is tried once per AuditCycleDays, so Yahoo is not asked for the same range every night.
/// </summary>
public sealed class HistoryAudit(
    YahooClient yahoo, PriceStore priceStore, JobLog jobLog, IOptions<RandataOptions> options, ILogger<HistoryAudit> logger)
{
    /// <summary>Suspicious days closer than this share one Yahoo request.</summary>
    private const int MaxDaysBetweenDates = 60;

    private sealed record SuspiciousRange(string Symbol, List<DateOnly> Dates);

    public async Task<AuditResult> RunAsync(IEnumerable<string> symbols)
    {
        var ranges = new List<SuspiciousRange>();
        foreach (var symbol in symbols)
        {
            // One symbol at a time: the whole table would not fit in the memory of a small server.
            var dates = PriceValidation.FindSuspiciousDates(await priceStore.GetHistoryAsync(symbol));
            ranges.AddRange(GroupNearbyDates(dates).Select(group => new SuspiciousRange(symbol, group)));
        }

        var today = UtcClock.Today;
        var dueRanges = ranges
            .Where(range => Rotation.IsDue($"{range.Symbol}:{range.Dates[0]:yyyy-MM-dd}", today, options.Value.AuditCycleDays))
            .ToList();
        // In random order, so ranges beyond the limit get their turn in another cycle.
        var chosenRanges = dueRanges.OrderBy(_ => Random.Shared.Next()).Take(options.Value.AuditMaxRangesPerNight).ToList();

        var repaired = 0;
        var unresolved = 0;
        foreach (var range in chosenRanges)
        {
            try
            {
                var repairedInRange = await RepairAsync(range);
                repaired += repairedInRange;
                unresolved += range.Dates.Count - repairedInRange;
            }
            catch (Exception error)
            {
                unresolved += range.Dates.Count;
                await jobLog.ErrorAsync($"History audit failed for {range.Symbol}", error, range.Symbol);
            }
            await options.Value.IngestionPace.WaitAsync();
        }

        var result = new AuditResult(repaired, unresolved, dueRanges.Count - chosenRanges.Count);
        logger.LogInformation("History audit finished: {Suspicious} suspicious bars stored, {Result}.",
            ranges.Sum(range => range.Dates.Count), result);
        return result;
    }

    /// <summary>Splits sorted dates into groups that are at most <see cref="MaxDaysBetweenDates"/> days apart.</summary>
    public static List<List<DateOnly>> GroupNearbyDates(IEnumerable<DateOnly> dates)
    {
        var groups = new List<List<DateOnly>>();
        foreach (var date in dates)
        {
            if (groups.Count > 0 && date.DayNumber - groups[^1][^1].DayNumber <= MaxDaysBetweenDates)
                groups[^1].Add(date);
            else
                groups.Add([date]);
        }
        return groups;
    }

    /// <summary>Replaces the bars of a range that Yahoo has good values for. Returns how many.</summary>
    private async Task<int> RepairAsync(SuspiciousRange range)
    {
        // The 90 days before show how much this symbol normally moves.
        var history = await yahoo.DownloadAsync(range.Symbol, range.Dates[0].AddDays(-90), range.Dates[^1].AddDays(4));
        var validBars = history.Bars.Where(PriceValidation.IsValid).ToList();
        var spikes = PriceValidation.FindSpikes(validBars);
        var repairs = validBars.Where(bar => range.Dates.Contains(bar.Date) && !spikes.Contains(bar.Date)).ToList();

        await priceStore.SaveBarsAsync(range.Symbol, repairs);
        foreach (var bar in repairs)
            await jobLog.InfoAsync(
                $"History audit repaired {range.Symbol} on {bar.Date:yyyy-MM-dd} from validated Yahoo history.", range.Symbol);
        foreach (var date in range.Dates.Except(repairs.Select(bar => bar.Date)))
        {
            var reason = spikes.Contains(date) ? "Yahoo history shows the same abnormal move" : "Yahoo returned no valid bar for that date";
            await jobLog.WarningAsync(
                $"History audit could not repair {range.Symbol} on {date:yyyy-MM-dd}: {reason}; stored data was left unchanged.", range.Symbol);
        }
        return repairs.Count;
    }
}
