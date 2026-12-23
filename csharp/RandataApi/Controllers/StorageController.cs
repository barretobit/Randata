using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;

namespace RandataApi.Controllers;

public sealed record StorageCredentials([Required] string User, [Required] string Password);

public sealed record NewStoredFile([Required] string User, [Required] string Password, [Required] string Code, JsonElement Data);

public sealed record StoredFileUpdate([Required] string User, [Required] string Password, JsonElement Data);

/// <summary>JSON documents, each stored under its own code and protected by a user name and password.</summary>
[ApiController]
[Tags("Storage")]
[Route("storage")]
public sealed class StorageController(StoredFileStore store) : ControllerBase
{
    /// <summary>Stores a new JSON document under a code that is not used yet</summary>
    [HttpPost("create")]
    public async Task<object> Create(NewStoredFile file)
    {
        RequireObject(file.Data);
        if (await store.GetAsync(file.Code) is not null)
            throw new ApiException(StatusCodes.Status409Conflict, "Code already exists.");
        await store.AddAsync(file.User, Passwords.Hash(file.Password), file.Code, file.Data.GetRawText());
        return new { Status = "created", file.Code };
    }

    /// <summary>Whether the password belongs to one of the user's documents</summary>
    [HttpPost("auth")]
    public async Task<object> Authenticate(StorageCredentials credentials)
    {
        var files = await store.GetOfUserAsync(credentials.User);
        if (files.Count == 0) throw ApiException.NotFound("User not found.");
        if (!files.Any(file => Passwords.Matches(credentials.Password, file.PassHash))) throw InvalidCredentials();
        return new { credentials.User, Authenticated = true };
    }

    /// <summary>The codes of a user's documents that have this password</summary>
    [HttpGet("list")]
    public async Task<object> List([Required] string user, [Required] string password)
    {
        var files = await store.GetOfUserAsync(user);
        if (files.Count == 0) throw ApiException.NotFound("No files found for user.");
        var codes = files.Where(file => Passwords.Matches(password, file.PassHash))
            .Select(file => new { file.Code, file.LastUpdated }).ToList();
        if (codes.Count == 0) throw InvalidCredentials();
        return new { User = user, codes.Count, Codes = codes };
    }

    /// <summary>One JSON document</summary>
    [HttpGet("{code}")]
    public async Task<object> Get(string code, [Required] string user, [Required] string password)
    {
        var file = await GetFileAsync(code, user, password);
        var json = file.JsonData is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(file.JsonData);
        return new { Code = code, file.User, Json = json, file.LastUpdated };
    }

    /// <summary>Replaces a JSON document</summary>
    [HttpPut("{code}")]
    public async Task<object> Update(string code, StoredFileUpdate update)
    {
        RequireObject(update.Data);
        await GetFileAsync(code, update.User, update.Password);
        await store.UpdateAsync(code, update.Data.GetRawText());
        return new { Status = "updated", Code = code };
    }

    /// <summary>Deletes a JSON document</summary>
    [HttpDelete("{code}")]
    public async Task<object> Delete(string code, StorageCredentials credentials)
    {
        await GetFileAsync(code, credentials.User, credentials.Password);
        await store.DeleteAsync(code);
        return new { Status = "deleted", Code = code };
    }

    private async Task<StoredFile> GetFileAsync(string code, string user, string password)
    {
        var file = await store.GetAsync(code) ?? throw ApiException.NotFound("Code not found.");
        return file.User == user && Passwords.Matches(password, file.PassHash) ? file : throw InvalidCredentials();
    }

    private static void RequireObject(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) throw ApiException.Unprocessable("`data` must be a JSON object.");
    }

    private static ApiException InvalidCredentials() => new(StatusCodes.Status401Unauthorized, "Invalid credentials.");
}
