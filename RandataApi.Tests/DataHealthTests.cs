using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class DataHealthTests
{
    private static readonly DateOnly Today = new(2026, 12, 23);

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, true)] // one missed night, made up for soon
    [InlineData(3, false)]
    public void The_newest_price_may_be_two_days_old(int age, bool isOk) =>
        Assert.Equal(isOk, Check(Enumerable.Repeat<int?>(age, 10)).Status == DataHealth.Ok);

    [Fact]
    public void One_asset_that_stopped_trading_is_named_but_is_no_alarm()
    {
        var report = Check([.. Enumerable.Repeat<int?>(0, 9), 11]);

        Assert.Equal(DataHealth.Ok, report.Status);
        Assert.Equal(new OutdatedAsset("S9", Today.AddDays(-11)), Assert.Single(report.OutdatedAssets));
    }

    [Fact]
    public void Many_outdated_or_empty_assets_are_an_alarm()
    {
        var report = Check([.. Enumerable.Repeat<int?>(0, 8), 11, null]);

        Assert.Equal(DataHealth.Outdated, report.Status);
        Assert.Equal(["S8", "S9"], report.OutdatedAssets.Select(asset => asset.Symbol));
    }

    /// <summary>One asset per age in days of its newest bar. Null: no bar at all.</summary>
    private static DataHealthReport Check(IEnumerable<int?> ages)
    {
        var assets = ages.Select((age, index) => (Symbol: $"S{index}", Age: age)).ToList();
        var catalog = new AssetCatalog(null!, NullLogger<AssetCatalog>.Instance);
        catalog.Load(assets.Select(asset => new Asset(asset.Symbol, asset.Symbol, AssetTypes.Stock, [], null)));
        var priceCache = new PriceCache(null!, Options.Create(new RandataOptions()), NullLogger<PriceCache>.Instance);
        priceCache.Load(assets.Where(asset => asset.Age is not null)
            .ToDictionary(asset => asset.Symbol, asset => new List<PriceBar> { SampleBars.Bar(Today.AddDays(-asset.Age!.Value), 1) }));
        return new DataHealth(catalog, priceCache).Check(Today);
    }
}
