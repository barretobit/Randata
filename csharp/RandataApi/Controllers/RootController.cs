using Microsoft.AspNetCore.Mvc;

namespace RandataApi.Controllers;

[ApiController]
[Tags("Status")]
[Route("")]
public sealed class RootController : ControllerBase
{
    /// <summary>The name of the API</summary>
    [HttpGet]
    public object Get() => new { Message = "Randata Finance API" };

    /// <summary>Whether the API is up, and which version and git commit is running. Does not use the database</summary>
    [HttpGet("health")]
    public object GetHealth() => new { Status = "ok", ApiVersion.Version, ApiVersion.Commit };
}
