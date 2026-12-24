using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Services;

namespace RandataApi.Controllers;

/// <summary>What to look at when something does not work, and who uses the API.</summary>
[ApiController]
[RequireAdminKey]
[Route("finance")]
public sealed class AdminDiagnosticsController(
    PriceCache priceCache, DataLoader dataLoader, LogStore logStore, RequestLogStore requestLogStore, ConnectionCheck connectionCheck) : ControllerBase
{
    /// <summary>Who uses the API</summary>
    /// <remarks>Requests by website, program and place. Without a website, it was a program or an address typed into a browser.</remarks>
    [HttpGet("admin/requests/sources")]
    public async Task<object> GetRequestSources([Range(1, RequestLogStore.RetentionDays)] int days = 30)
    {
        var sources = await requestLogStore.GetSourcesAsync(DateTime.UtcNow.AddDays(-days));
        return new { sources.Count, Sources = sources };
    }

    /// <summary>Latest requests</summary>
    [HttpGet("admin/requests")]
    public async Task<object> GetRequests([Range(1, 1_000)] int limit = 100)
    {
        var requests = await requestLogStore.GetNewestAsync(limit);
        return new { requests.Count, Requests = requests };
    }

    /// <summary>Job logs, last 7 days</summary>
    [HttpGet("logs")]
    public Task<object> GetRecentLogs() => GetLogsAsync(days: 7);

    /// <summary>Job logs, last 90 days</summary>
    [HttpGet("logs/all")]
    public Task<object> GetAllLogs() => GetLogsAsync(LogStore.RetentionDays);

    /// <summary>Cache details</summary>
    [HttpGet("admin/cache/details")]
    public object GetCacheDetails() => priceCache.Details();

    /// <summary>Reload cache</summary>
    [HttpPost("admin/cache/refresh")]
    public async Task<object> RefreshCache()
    {
        if (!await dataLoader.LoadAsync())
            throw new ApiException(StatusCodes.Status503ServiceUnavailable, "Cache refresh failed.");
        return new
        {
            Status = "done",
            RefreshedAt = priceCache.LoadedAt,
            Symbols = priceCache.Histories.Count,
            TotalRows = priceCache.Histories.Values.Sum(history => history.Count),
        };
    }

    /// <summary>Check database connection</summary>
    [HttpGet("admin/database/check")]
    public Task<object> CheckDatabase() => connectionCheck.RunAsync();

    private async Task<object> GetLogsAsync(int days)
    {
        var logs = await logStore.GetSinceAsync(DateTime.UtcNow.AddDays(-days));
        return new { logs.Count, Logs = logs };
    }
}
