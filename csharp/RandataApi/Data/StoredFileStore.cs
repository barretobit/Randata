using Dapper;
using RandataApi.Models;

namespace RandataApi.Data;

/// <summary>The file_storage table.</summary>
public sealed class StoredFileStore(Database database)
{
    private const string Columns = "user, pass_hash, code, json_data, last_updated";

    public async Task<StoredFile?> GetAsync(string code)
    {
        await using var connection = await database.OpenAsync();
        return await connection.QuerySingleOrDefaultAsync<StoredFile>(
            $"SELECT {Columns} FROM file_storage WHERE code = @code", new { code });
    }

    /// <summary>Every file of a user, last changed first, without its JSON document.</summary>
    public async Task<List<StoredFile>> GetOfUserAsync(string user)
    {
        await using var connection = await database.OpenAsync();
        var files = await connection.QueryAsync<StoredFile>(
            "SELECT user, pass_hash, code, last_updated FROM file_storage WHERE user = @user ORDER BY last_updated DESC", new { user });
        return files.AsList();
    }

    public async Task AddAsync(string user, string passwordHash, string code, string json)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync(
            "INSERT INTO file_storage (user, pass_hash, code, json_data) VALUES (@user, @passwordHash, @code, @json)",
            new { user, passwordHash, code, json });
    }

    public async Task UpdateAsync(string code, string json)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync(
            "UPDATE file_storage SET json_data = @json, last_updated = NOW() WHERE code = @code", new { code, json });
    }

    public async Task DeleteAsync(string code)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync("DELETE FROM file_storage WHERE code = @code", new { code });
    }
}
