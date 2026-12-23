using System.Text.Json;
using Dapper;
using MySqlConnector;
using RandataApi.Models;

namespace RandataApi.Data;

/// <summary>The assets table: every symbol the API tracks.</summary>
public sealed class AssetStore(Database database)
{
    private const string Columns = "symbol, name, asset_type, properties, inception_date";

    /// <summary>Every tracked asset, in the order they were added.</summary>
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

    /// <summary>Adds an asset. Returns false when its symbol is already tracked.</summary>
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

    /// <summary>Stores the name and properties of an asset that is already tracked.</summary>
    public async Task UpdateAsync(Asset asset)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync(
            "UPDATE assets SET name = @Name, properties = @properties WHERE symbol = @Symbol",
            new { asset.Symbol, asset.Name, properties = JsonSerializer.Serialize(asset.Properties) });
    }

    /// <summary>Stores the price currency of a tracked asset that has none yet. Returns whether it was stored.</summary>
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

    /// <summary>Stores the first trading day of an asset that has none yet.</summary>
    public async Task SetInceptionDateIfMissingAsync(string symbol, DateOnly inceptionDate)
    {
        await using var connection = await database.OpenAsync();
        await connection.ExecuteAsync(
            "UPDATE assets SET inception_date = @inceptionDate WHERE symbol = @symbol AND inception_date IS NULL",
            new { symbol, inceptionDate });
    }

    /// <summary>A row as stored: the properties are JSON text.</summary>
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
