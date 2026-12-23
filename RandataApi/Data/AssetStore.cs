using System.Text.Json;
using Dapper;
using MySqlConnector;
using RandataApi.Models;

namespace RandataApi.Data;

public sealed class AssetStore(Database database)
{
    private const string Columns = "symbol, name, asset_type, properties, inception_date";

    public async Task<List<Asset>> GetAllAsync()
    {
        await using var connection = await database.OpenAsync();
        var rows = await connection.QueryAsync<Row>($"SELECT {Columns} FROM assets ORDER BY id");
        return rows.Select(row => row.ToAsset()).ToList();
    }

    public async Task<Asset?> GetAsync(string symbol)
    {
        await using var connection = await database.OpenAsync();
        var row = await connection.QuerySingleOrDefaultAsync<Row>(
            $"SELECT {Columns} FROM assets WHERE symbol = @symbol", new { symbol });
        return row?.ToAsset();
    }

    public async Task<bool> AddAsync(Asset asset)
    {
        await using var connection = await database.OpenAsync();
        try
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO assets (symbol, name, asset_type, properties, inception_date)
                VALUES (@Symbol, @Name, @AssetType, @properties, @InceptionDate)
                """,
                new { asset.Symbol, asset.Name, asset.AssetType, properties = JsonSerializer.Serialize(asset.Properties), asset.InceptionDate });
            return true;
        }
        catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            return false;
        }
    }

    public async Task UpdateAsync(Asset asset)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync(
            "UPDATE assets SET name = @Name, properties = @properties WHERE symbol = @Symbol",
            new { asset.Symbol, asset.Name, properties = JsonSerializer.Serialize(asset.Properties) });
    }

    public async Task<bool> SetCurrencyIfMissingAsync(string symbol, string currency)
    {
        await using var connection = await database.OpenAsync();
        var changedRows = await connection.ExecuteAsync(
            """
            UPDATE assets
            SET properties = JSON_SET(COALESCE(properties, '{}'), '$.currency', @currency)
            WHERE symbol = @symbol AND JSON_EXTRACT(COALESCE(properties, '{}'), '$.currency') IS NULL
            """,
            new { symbol, currency });
        return changedRows > 0;
    }

    public async Task SetInceptionDateIfMissingAsync(string symbol, DateOnly inceptionDate)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync(
            "UPDATE assets SET inception_date = @inceptionDate WHERE symbol = @symbol AND inception_date IS NULL",
            new { symbol, inceptionDate });
    }

    private sealed record Row
    {
        public string Symbol { get; init; } = "";
        public string Name { get; init; } = "";
        public string AssetType { get; init; } = "";
        public string? Properties { get; init; }
        public DateOnly? InceptionDate { get; init; }

        public Asset ToAsset()
        {
            var properties = string.IsNullOrEmpty(Properties)
                ? null
                : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Properties);
            return new Asset(Symbol, Name, AssetType, properties ?? [], InceptionDate);
        }
    }
}
