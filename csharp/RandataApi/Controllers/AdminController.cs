using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

public sealed record AddAssetRequest([Required] string Symbol, string? Name, string? AssetType, Dictionary<string, JsonElement>? Properties);

public sealed record OnboardAssetRequest([Required] string Symbol, string? Name, string? AssetType);

/// <param name="Name">New name, or null to keep it.</param>
/// <param name="Properties">Properties to set; one set to null is removed, the others stay.</param>
public sealed record UpdateAssetRequest([MaxLength(100)] string? Name, Dictionary<string, JsonElement>? Properties);

/// <summary>Managing the catalog, downloads, the cache and logs. Every request needs the X-Admin-Key header.</summary>
[ApiController]
[RequireAdminKey]
[Tags("Finance: admin")]
[Route("finance")]
public sealed class AdminController(
    AssetCatalog catalog, PriceCache priceCache, DataLoader dataLoader, AssetStore assetStore, PriceStore priceStore,
    LogStore logStore, YahooClient yahoo, SymbolIngestion ingestion, BulkJobs bulkJobs, ConnectionCheck connectionCheck) : ControllerBase
{
    // A property with one of these names would hide the asset's own field.
    private static readonly string[] ReservedPropertyNames = ["symbol", "name"];

    // ---- Catalog

    /// <summary>Every tracked asset, from the database</summary>
    [HttpGet("admin/assets")]
    public async Task<object> GetAssets() => new { Assets = await assetStore.GetAllAsync() };

    /// <summary>Whether Yahoo knows a symbol, with its name, type and currency</summary>
    [HttpGet("admin/assets/check")]
    public async Task<object> CheckSymbol([Required] string symbol)
    {
        YahooHistory? history = null;
        string? note = null;
        try
        {
            history = await DownloadLastWeekAsync(symbol);
        }
        catch (YahooException error)
        {
            note = error.Message;
        }
        return new
        {
            Symbol = symbol,
            Exists = history is not null,
            ConfirmedBy = history is null ? Array.Empty<string>() : ["yahoo.chart"],
            history?.Details.Name,
            SuggestedType = history?.Details.AssetType,
            history?.Details.Currency,
            InceptionDate = history?.Details.FirstTradeDate,
            LatestClose = history?.Bars.LastOrDefault(bar => bar.Close is not null).Close,
            Note = note,
            AlreadyTracked = await assetStore.GetAsync(symbol) is not null,
        };
    }

    /// <summary>Adds a symbol to the catalog. Yahoo fills in the name and type that are left out</summary>
    /// <remarks>Its history is not downloaded: use "onboard" for both in one step.</remarks>
    [HttpPost("admin/assets")]
    public async Task<Asset> AddAsset(AddAssetRequest request)
    {
        var asset = await AddToCatalogAsync(request.Symbol, request.Name, request.AssetType, request.Properties);
        await catalog.LoadAsync();
        return asset;
    }

    /// <summary>Adds a symbol to the catalog and downloads its history</summary>
    [HttpPost("admin/assets/onboard")]
    public async Task<object> OnboardAsset(OnboardAssetRequest request)
    {
        var asset = await AddToCatalogAsync(request.Symbol, request.Name, request.AssetType);
        int rowsWritten;
        try
        {
            rowsWritten = await ingestion.BackfillAsync(asset.Symbol);
        }
        catch (Exception error)
        {
            await catalog.LoadAsync();
            throw new ApiException(StatusCodes.Status502BadGateway,
                $"Asset '{asset.Symbol}' was added, but the history backfill failed: {error.Message}. "
                + $"Retry via POST /finance/admin/assets/{asset.Symbol}/backfill.");
        }
        await dataLoader.LoadAsync();
        return new { Status = "done", Asset = asset, RowsWritten = rowsWritten, Latest = await priceStore.GetLatestBarAsync(asset.Symbol) };
    }

    /// <summary>Changes the name or properties of a tracked asset. What the body leaves out stays as it is</summary>
    [HttpPatch("admin/assets/{symbol}")]
    public async Task<Asset> UpdateAsset(string symbol, UpdateAssetRequest request)
    {
        var name = request.Name?.Trim();
        var changes = request.Properties ?? [];
        if (name == "") throw ApiException.Unprocessable("The name cannot be blank.");
        if (ReservedPropertyNames.Any(changes.ContainsKey))
            throw ApiException.Unprocessable("Properties cannot be named symbol or name: set the name with the `name` field.");
        if (name is null && changes.Count == 0)
            throw ApiException.Unprocessable("Nothing to change: send a `name` and/or `properties`.");

        var asset = await GetTrackedAssetAsync(symbol);
        var updated = asset with { Name = name ?? asset.Name, Properties = MergeProperties(asset.Properties, changes) };
        await assetStore.UpdateAsync(updated);
        await catalog.LoadAsync();
        return updated;
    }

    // ---- Downloads of one symbol

    /// <summary>Downloads the full history of any Yahoo symbol, tracked or not</summary>
    [HttpPost("admin/backfill-symbol")]
    public async Task<object> BackfillSymbol([Required] string symbol)
    {
        var rowsWritten = await ingestion.BackfillAsync(symbol);
        if (rowsWritten > 0) await dataLoader.LoadAsync();
        return new
        {
            Status = rowsWritten > 0 ? "done" : "no_data",
            Symbol = symbol,
            RowsWritten = rowsWritten,
            Latest = await priceStore.GetLatestBarAsync(symbol),
        };
    }

    /// <summary>Downloads the full history of one tracked asset</summary>
    [HttpPost("admin/assets/{symbol}/backfill")]
    public async Task<object> BackfillAsset(string symbol)
    {
        await GetTrackedAssetAsync(symbol);
        return await BackfillSymbol(symbol);
    }

    // ---- Jobs over every symbol: one at a time, 409 while another one runs

    /// <summary>Downloads the full history of every tracked asset. Takes many minutes</summary>
    [HttpPost("admin/backfill")]
    public Task<object> BackfillAll() => RunJobAsync(bulkJobs.BackfillAllAsync);

    /// <summary>Downloads the full history of the assets that lack some of it. Slow, so Yahoo does not block the server</summary>
    [HttpPost("admin/backfill-missing")]
    public Task<object> BackfillMissing() => RunJobAsync(bulkJobs.BackfillMissingAsync);

    /// <summary>Runs the nightly ingestion now</summary>
    [HttpPost("admin/ingest-daily")]
    public Task<object> IngestDaily() => RunJobAsync(bulkJobs.IngestDailyAsync);

    /// <summary>Stores the first trading day of every asset that has none yet</summary>
    [HttpPost("admin/assets/backfill-inception-dates")]
    public async Task<object> BackfillInceptionDates()
    {
        var results = await bulkJobs.BackfillInceptionDatesAsync();
        return new
        {
            Status = "done",
            FetchedAt = DateTimeOffset.UtcNow,
            Results = results.Select(result => new { Symbol = result.Key, InceptionDate = result.Value }),
        };
    }

    // ---- Cache, logs and database

    /// <summary>What the price cache holds per symbol, and how much memory it takes</summary>
    [HttpGet("admin/cache/details")]
    public object GetCacheDetails() => priceCache.Details();

    /// <summary>Loads the catalog and the prices from the database again. Downloads nothing from Yahoo</summary>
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

    /// <summary>Logs of the ingestion jobs of the last 7 days, newest first</summary>
    [HttpGet("logs")]
    public async Task<object> GetRecentLogs()
    {
        var logs = await logStore.GetSinceAsync(DateTime.UtcNow.AddDays(-7));
        return new { logs.Count, Logs = logs };
    }

    /// <summary>Finds out why the database cannot be reached. Takes up to 35 seconds and changes nothing</summary>
    [HttpGet("admin/database/check")]
    public Task<object> CheckDatabase() => connectionCheck.RunAsync();

    /// <summary>Applies property changes: a value sets the property, null removes it, the others stay.</summary>
    public static Dictionary<string, JsonElement> MergeProperties(
        Dictionary<string, JsonElement> current, Dictionary<string, JsonElement> changes)
    {
        var merged = new Dictionary<string, JsonElement>(current);
        foreach (var (property, value) in changes)
        {
            if (value.ValueKind == JsonValueKind.Null) merged.Remove(property);
            else merged[property] = value;
        }
        return merged;
    }

    /// <summary>Adds an asset, with the details Yahoo has for it. What the request gives wins over Yahoo.</summary>
    private async Task<Asset> AddToCatalogAsync(
        string symbol, string? name, string? assetType, Dictionary<string, JsonElement>? properties = null)
    {
        if (assetType is not null && !AssetTypes.Groups.ContainsKey(assetType))
            throw ApiException.Unprocessable(
                $"Invalid asset_type '{assetType}'. Must be one of {string.Join(", ", AssetTypes.Groups.Keys)}.");
        if (await assetStore.GetAsync(symbol) is not null) throw AlreadyTracked(symbol);

        YahooSymbolDetails details;
        try
        {
            details = (await DownloadLastWeekAsync(symbol)).Details;
        }
        catch (YahooException error) when (error.SymbolNotFound)
        {
            throw ApiException.Unprocessable($"Symbol '{symbol}' was not found on Yahoo Finance.");
        }
        assetType ??= details.AssetType ?? throw ApiException.Unprocessable(
            $"Could not infer an asset category for '{symbol}'. Provide an explicit asset_type.");
        properties ??= [];
        if (details.Currency is not null)
            properties.TryAdd("currency", JsonSerializer.SerializeToElement(details.Currency));

        var asset = new Asset(symbol, name ?? details.Name ?? symbol, assetType, properties, details.FirstTradeDate);
        return await assetStore.AddAsync(asset) ? asset : throw AlreadyTracked(symbol);
    }

    private Task<YahooHistory> DownloadLastWeekAsync(string symbol) =>
        yahoo.DownloadAsync(symbol, UtcClock.Today.AddDays(-7), UtcClock.Today.AddDays(1));

    private async Task<Asset> GetTrackedAssetAsync(string symbol) =>
        await assetStore.GetAsync(symbol) ?? throw ApiException.NotFound(
            $"Symbol '{symbol}' is not in the assets table. Add it first via POST /finance/admin/assets.");

    /// <summary>Runs a job, then answers with the stored rows and the latest bar of every symbol.</summary>
    private async Task<object> RunJobAsync(Func<Task<List<SymbolResult>>> job)
    {
        var resultBySymbol = (await job()).ToDictionary(result => result.Symbol);
        await dataLoader.LoadAsync();

        // Every tracked asset, then the symbols the job updated that are stored without being tracked.
        var assets = (await assetStore.GetAllAsync()).ToDictionary(asset => asset.Symbol);
        var symbols = assets.Keys.Union(resultBySymbol.Keys).ToList();
        var latestBars = await priceStore.GetLatestBarsAsync(symbols);
        return new
        {
            Status = "done",
            FetchedAt = DateTimeOffset.UtcNow,
            Results = symbols.Select(symbol =>
            {
                var asset = assets.GetValueOrDefault(symbol);
                var result = resultBySymbol.GetValueOrDefault(symbol);
                return new
                {
                    Symbol = symbol,
                    asset?.Name,
                    asset?.AssetType,
                    RowsWritten = result?.Error ?? (object?)result?.RowsWritten,
                    Latest = latestBars.TryGetValue(symbol, out var bar) ? bar : (PriceBar?)null,
                };
            }),
        };
    }

    private static ApiException AlreadyTracked(string symbol) =>
        new(StatusCodes.Status409Conflict, $"Symbol '{symbol}' is already tracked.");
}
