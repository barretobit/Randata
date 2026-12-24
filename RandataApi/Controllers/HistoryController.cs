using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

/// <summary>Many assets at once.</summary>
[ApiController]
[Route("finance")]
public sealed class HistoryController(
    PriceCache priceCache, PriceStore priceStore, DocumentCache documents, HistoryDocuments historyDocuments, HistoryStream historyStream) : ControllerBase
{
    private const int MaxRangeRows = 50_000;

    /// <summary>Full history</summary>
    [HttpGet("history/all")]
    [EnableRateLimiting(RateLimits.LargeAnswers)]
    public Task GetAll([Range(1, 500_000)] int limit = 50_000) =>
        historyStream.WriteAllBarsAsync(Response, limit, HttpContext.RequestAborted);

    /// <summary>History between two dates</summary>
    /// <remarks>At most 50,000 bars.</remarks>
    [HttpGet("history/range")]
    [EnableRateLimiting(RateLimits.LargeAnswers)]
    public async Task<IActionResult> GetRange([Required] DateOnly? from, [Required] DateOnly? to)
    {
        ApiException.ThrowIfReversed(from, to);
        return this.GzippedJson(await documents.GetAsync($"history_range:{from:yyyy-MM-dd}:{to:yyyy-MM-dd}", async () =>
        {
            var isCached = priceCache.IsLoaded && from >= priceCache.WindowStart;
            var bars = isCached
                ? CachedBarsBetween(from!.Value, to!.Value)
                : await priceStore.GetBarsBetweenAsync(from!.Value, to!.Value, MaxRangeRows + 1);
            if (bars.Count > MaxRangeRows)
                throw new ApiException(StatusCodes.Status413PayloadTooLarge, $"Date range exceeds the {MaxRangeRows:N0}-row limit.");
            return new { bars.Count, From = from, To = to, Data = bars, Source = isCached ? "cache" : "database" };
        }));
    }

    /// <summary>History of one year</summary>
    [HttpGet("history/year/{year:int}")]
    public async Task<IActionResult> GetYear([Range(1970, 2200)] int year) =>
        this.GzippedJson(await historyDocuments.GetYearAsync(year));

    /// <summary>Dividends</summary>
    [HttpGet("dividends")]
    public async Task<IActionResult> GetDividends() => this.GzippedJson(await historyDocuments.GetDividendsAsync());

    private List<SymbolPriceBar> CachedBarsBetween(DateOnly from, DateOnly to) =>
        priceCache.Histories
            .SelectMany(entry => entry.Value
                .Where(bar => bar.Date >= from && bar.Date <= to)
                .Select(bar => new SymbolPriceBar(entry.Key, bar)))
            .Take(MaxRangeRows + 1)
            .ToList();
}
