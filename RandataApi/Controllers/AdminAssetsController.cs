using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Controllers;

public sealed record AddAssetRequest(
    [Required, MaxLength(AssetEditor.MaxSymbolLength)] string Symbol, [MaxLength(AssetEditor.MaxNameLength)] string? Name,
    string? AssetType, Dictionary<string, JsonElement>? Properties);

public sealed record OnboardAssetRequest(
    [Required, MaxLength(AssetEditor.MaxSymbolLength)] string Symbol, [MaxLength(AssetEditor.MaxNameLength)] string? Name,
    string? AssetType);

public sealed record UpdateAssetRequest([MaxLength(AssetEditor.MaxNameLength)] string? Name, Dictionary<string, JsonElement>? Properties);

/// <summary>One asset or symbol at a time.</summary>
[ApiController]
[RequireAdminKey]
[Route("finance/admin")]
public sealed class AdminAssetsController(
    AssetEditor assetEditor, AssetStore assetStore, PriceStore priceStore, SymbolIngestion ingestion, DataLoader dataLoader) : ControllerBase
{
    /// <summary>List assets</summary>
    [HttpGet("assets")]
    public async Task<object> GetAssets() => new { Assets = await assetStore.GetAllAsync() };

    /// <summary>Check symbol on Yahoo</summary>
    [HttpGet("assets/check")]
    public async Task<object> CheckSymbol([Required] string symbol, CancellationToken cancellationToken)
    {
        YahooHistory? history = null;
        string? note = null;
        try
        {
            history = await assetEditor.DownloadLastWeekAsync(symbol, cancellationToken);
        }
        catch (YahooException error) when (error.SymbolNotFound)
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

    /// <summary>Add asset</summary>
    [HttpPost("assets")]
    public Task<Asset> AddAsset(AddAssetRequest request) =>
        assetEditor.AddAsync(request.Symbol, request.Name, request.AssetType, request.Properties);

    /// <summary>Add asset with history</summary>
    [HttpPost("assets/onboard")]
    public async Task<object> OnboardAsset(OnboardAssetRequest request)
    {
        var asset = await assetEditor.AddAsync(request.Symbol, request.Name, request.AssetType);
        int rowsWritten;
        try
        {
            rowsWritten = await ingestion.BackfillAsync(asset.Symbol);
        }
        catch (Exception error)
        {
            throw new ApiException(StatusCodes.Status502BadGateway,
                $"Asset '{asset.Symbol}' was added, but the history backfill failed: {error.Message}. "
                + $"Retry via POST /finance/admin/assets/{asset.Symbol}/backfill.");
        }
        await dataLoader.LoadAsync();
        return new { Status = "done", Asset = asset, RowsWritten = rowsWritten, Latest = await priceStore.GetLatestBarAsync(asset.Symbol) };
    }

    /// <summary>Update asset</summary>
    /// <remarks>A property set to null is removed.</remarks>
    [HttpPatch("assets/{symbol}")]
    public Task<Asset> UpdateAsset(string symbol, UpdateAssetRequest request) =>
        assetEditor.UpdateAsync(symbol, request.Name, request.Properties ?? []);

    /// <summary>Download symbol history</summary>
    [HttpPost("backfill-symbol")]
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

    /// <summary>Download asset history</summary>
    [HttpPost("assets/{symbol}/backfill")]
    public async Task<object> BackfillAsset(string symbol)
    {
        var asset = await assetEditor.GetAsync(symbol);
        return await BackfillSymbol(asset.Symbol);
    }
}
