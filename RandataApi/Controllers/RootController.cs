using Microsoft.AspNetCore.Mvc;
using RandataApi.Services;

namespace RandataApi.Controllers;

[ApiController]
[Route("")]
public sealed class RootController(DataHealth dataHealth) : ControllerBase
{
    /// <summary>API name</summary>
    [HttpGet]
    public object Get() => new { Message = "Randata Finance API" };

    /// <summary>Health and version</summary>
    [HttpGet("health")]
    [HttpHead("health")] // Monitoring services such as UptimeRobot send HEAD.
    public object GetHealth() => new { Status = "ok", ApiVersion.Version, ApiVersion.Commit };

    /// <summary>Health of the prices</summary>
    /// <remarks>HTTP 503 when the prices are outdated or not loaded.</remarks>
    [HttpGet("health/data")]
    [HttpHead("health/data")]
    public ObjectResult GetDataHealth()
    {
        var report = dataHealth.Check(UtcClock.Today);
        return StatusCode(report.Status == DataHealth.Ok ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable, report);
    }
}
