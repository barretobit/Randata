using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;

namespace RandataApi.Controllers;

public sealed record HomeLoginRequest([Required] string User, [Required] string Pass);

/// <summary>Real-estate listings with their visits and links.</summary>
[ApiController]
[Tags("Homes")]
[Route("homes")]
public sealed class HomesController(HomeStore store) : ControllerBase
{
    /// <summary>Checks a user name and password, and answers with the user_id for the other requests</summary>
    [HttpPost("auth/login")]
    public async Task<object> Login(HomeLoginRequest request)
    {
        var user = await store.GetUserAsync(request.User) ?? throw ApiException.NotFound("User not found.");
        if (!Passwords.Matches(request.Pass, user.Pass))
            throw new ApiException(StatusCodes.Status401Unauthorized, "Invalid credentials.");
        return new { UserId = user.Id, request.User, user.CombinedIncome, Authenticated = true };
    }

    /// <summary>Adds a home. Every field except user_id is optional</summary>
    [HttpPost]
    public async Task<object> AddHome(NewHome home) => new { Status = "created", Id = await store.AddHomeAsync(home) };

    /// <summary>The homes of one user, last changed first</summary>
    [HttpGet]
    public async Task<object> GetHomes([FromQuery(Name = "user_id"), Required] long? userId)
    {
        var homes = await store.GetHomesAsync(userId!.Value);
        return new { UserId = userId, homes.Count, Homes = homes };
    }

    /// <summary>One home with its visits and links</summary>
    [HttpGet("{homeId:long}")]
    public async Task<Home> GetHome(long homeId) => await RequireHomeAsync(homeId) with
    {
        Visits = await store.GetVisitsAsync(homeId),
        Links = await store.GetLinksAsync(homeId),
    };

    /// <summary>Changes the fields that are sent, the others stay</summary>
    [HttpPut("{homeId:long}")]
    public async Task<object> UpdateHome(long homeId, HomeFields fields)
    {
        await RequireHomeAsync(homeId);
        if (fields == new HomeFields()) throw NothingToUpdate();
        await store.UpdateHomeAsync(homeId, fields);
        return Updated(homeId);
    }

    /// <summary>Deletes a home with its visits and links</summary>
    [HttpDelete("{homeId:long}")]
    public async Task<object> DeleteHome(long homeId) =>
        await store.DeleteHomeAsync(homeId) ? Deleted(homeId) : throw ApiException.NotFound("Home not found.");

    // ---- Visits

    /// <summary>Adds a visit. Date and time are optional</summary>
    [HttpPost("{homeId:long}/visits")]
    public async Task<object> AddVisit(long homeId, VisitFields visit)
    {
        await RequireHomeAsync(homeId);
        return new { Status = "created", Id = await store.AddVisitAsync(homeId, visit), HomeId = homeId };
    }

    /// <summary>The visits of one home, latest first</summary>
    [HttpGet("{homeId:long}/visits")]
    public async Task<object> GetVisits(long homeId)
    {
        await RequireHomeAsync(homeId);
        var visits = await store.GetVisitsAsync(homeId);
        return new { HomeId = homeId, visits.Count, Visits = visits };
    }

    /// <summary>Changes the date or time of a visit</summary>
    [HttpPut("{homeId:long}/visits/{visitId:long}")]
    public async Task<object> UpdateVisit(long homeId, long visitId, VisitFields visit)
    {
        if (visit == new VisitFields()) throw NothingToUpdate();
        return await store.UpdateVisitAsync(homeId, visitId, visit) ? Updated(visitId) : throw ApiException.NotFound("Visit not found.");
    }

    /// <summary>Deletes a visit</summary>
    [HttpDelete("{homeId:long}/visits/{visitId:long}")]
    public async Task<object> DeleteVisit(long homeId, long visitId) =>
        await store.DeleteVisitAsync(homeId, visitId) ? Deleted(visitId) : throw ApiException.NotFound("Visit not found.");

    // ---- Links

    /// <summary>Adds a link: a listing page, a map, ...</summary>
    [HttpPost("{homeId:long}/links")]
    public async Task<object> AddLink(long homeId, LinkFields link)
    {
        await RequireHomeAsync(homeId);
        return new { Status = "created", Id = await store.AddLinkAsync(homeId, link), HomeId = homeId };
    }

    /// <summary>The links of one home</summary>
    [HttpGet("{homeId:long}/links")]
    public async Task<object> GetLinks(long homeId)
    {
        await RequireHomeAsync(homeId);
        var links = await store.GetLinksAsync(homeId);
        return new { HomeId = homeId, links.Count, Links = links };
    }

    /// <summary>Changes the title or address of a link</summary>
    [HttpPut("{homeId:long}/links/{linkId:long}")]
    public async Task<object> UpdateLink(long homeId, long linkId, LinkFields link)
    {
        if (link == new LinkFields()) throw NothingToUpdate();
        return await store.UpdateLinkAsync(homeId, linkId, link) ? Updated(linkId) : throw ApiException.NotFound("Link not found.");
    }

    /// <summary>Deletes a link</summary>
    [HttpDelete("{homeId:long}/links/{linkId:long}")]
    public async Task<object> DeleteLink(long homeId, long linkId) =>
        await store.DeleteLinkAsync(homeId, linkId) ? Deleted(linkId) : throw ApiException.NotFound("Link not found.");

    private async Task<Home> RequireHomeAsync(long homeId) =>
        await store.GetHomeAsync(homeId) ?? throw ApiException.NotFound("Home not found.");

    private static object Updated(long id) => new { Status = "updated", Id = id };

    private static object Deleted(long id) => new { Status = "deleted", Id = id };

    private static ApiException NothingToUpdate() => ApiException.BadRequest("Nothing to update.");
}
