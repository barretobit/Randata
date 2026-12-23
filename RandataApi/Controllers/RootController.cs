using Microsoft.AspNetCore.Mvc;

namespace RandataApi.Controllers;

[ApiController]
[Route("")]
public sealed class RootController : ControllerBase
{
    /// <summary>API name</summary>
    [HttpGet]
    public object Get() => new { Message = "Randata Finance API" };

    /// <summary>Health and version</summary>
    [HttpGet("health")]
    [HttpHead("health")] // Monitoring services such as UptimeRobot send HEAD.
    public object GetHealth() => new { Status = "ok", ApiVersion.Version, ApiVersion.Commit };
}
