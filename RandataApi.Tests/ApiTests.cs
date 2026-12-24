using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

/// <summary>Runs the API without a database: what it holds in memory is still served.</summary>
public sealed class ApiTests : IClassFixture<ApiTests.ApiFactory>
{
    public sealed class ApiFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // An own environment, so the settings of this computer (Development, Production) are never read.
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Randata", "Server=127.0.0.1;Port=1;ConnectionTimeout=1");
            builder.UseSetting("Randata:AdminKey", "right-key");
            builder.UseSetting("Randata:NightlyJobsEnabled", "false");
            builder.UseSetting("Randata:RequestsPerMinute", "10000");
            builder.UseSetting("Randata:VisitorLocationsEnabled", "false");
        }
    }

    private readonly HttpClient client;
    private readonly DateOnly today = UtcClock.Today;

    public ApiTests(ApiFactory factory)
    {
        client = factory.CreateClient();
        var properties = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"display":"XAU","currency":"USD"}""")!;
        factory.Services.GetRequiredService<AssetCatalog>().Load([new Asset("GC=F", "Gold", AssetTypes.Metal, properties, null)]);
        factory.Services.GetRequiredService<PriceCache>().Load(new Dictionary<string, List<PriceBar>>
        {
            ["GC=F"] = [SampleBars.Bar(today.AddDays(-8), 100), SampleBars.Bar(today.AddDays(-1), 104), SampleBars.Bar(today, 105.5)],
        });
    }

    [Fact]
    public async Task Health_needs_no_database()
    {
        var answer = await GetAsync("/health");
        Assert.Equal("ok", answer.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Health_answers_the_head_requests_of_monitoring_services()
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, "/health");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Data_health_is_ok_with_current_prices()
    {
        var answer = await GetAsync("/health/data");

        Assert.Equal("ok", answer.GetProperty("status").GetString());
        Assert.Equal($"{today:yyyy-MM-dd}", answer.GetProperty("newest_date").GetString());
        using var request = new HttpRequestMessage(HttpMethod.Head, "/health/data");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task The_catalog_shows_the_properties_next_to_the_name()
    {
        var answer = await GetAsync("/finance/assets");

        Assert.Equal("""[{"symbol":"GC=F","name":"Gold","display":"XAU","currency":"USD"}]""", answer.GetProperty("precious_metals").GetRawText());
        Assert.Equal(["fx_pairs", "indexes", "precious_metals", "stocks", "etfs", "crypto"], answer.EnumerateObject().Select(group => group.Name));
    }

    [Theory]
    [InlineData("/finance/cache/all")]
    [InlineData("/finance/cache/metals")]
    public async Task Cached_histories_are_served(string path)
    {
        var answer = await GetAsync(path);

        Assert.Equal(3, answer.GetProperty("count").GetInt32());
        Assert.Equal(105.5, answer.GetProperty("data")[0].GetProperty("history")[2].GetProperty("close").GetDouble());
    }

    [Fact]
    public async Task A_recent_date_range_comes_from_the_cache()
    {
        var answer = await GetAsync($"/finance/history/range?from={today.AddDays(-2):yyyy-MM-dd}&to={today:yyyy-MM-dd}");

        Assert.Equal("cache", answer.GetProperty("source").GetString());
        Assert.Equal(2, answer.GetProperty("count").GetInt32());
        Assert.Equal("GC=F", answer.GetProperty("data")[0].GetProperty("symbol").GetString());
    }

    [Fact]
    public async Task The_overview_works_without_the_database()
    {
        var answer = await GetAsync("/finance/overview");
        var asset = answer.GetProperty("assets")[0];

        Assert.Equal(104, asset.GetProperty("base").GetProperty("1d").GetDouble());
        Assert.Equal(100, asset.GetProperty("base").GetProperty("1w").GetDouble());
        Assert.Equal(JsonValueKind.Null, asset.GetProperty("base").GetProperty("10y").ValueKind);
        Assert.True(asset.TryGetProperty("high_52w", out _));
    }

    [Fact]
    public async Task The_closes_of_one_asset_fall_back_to_the_cache()
    {
        var answer = await GetAsync("/finance/overview/GC=F");

        Assert.Equal("cache", answer.GetProperty("source").GetString());
        Assert.Equal(3, answer.GetProperty("close").GetArrayLength());
        Assert.Equal(3, answer.GetProperty("real_close").GetArrayLength());

        var period = await GetAsync($"/finance/overview/GC=F?from={today.AddDays(-2):yyyy-MM-dd}&to={today.AddDays(-1):yyyy-MM-dd}");
        Assert.Equal("[104]", period.GetProperty("real_close").GetRawText());
    }

    [Fact]
    public async Task A_client_that_accepts_gzip_gets_the_compressed_document()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/finance/cache/all");
        request.Headers.Add("Accept-Encoding", "gzip");

        var response = await client.SendAsync(request);

        Assert.Equal(["gzip"], response.Content.Headers.ContentEncoding);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("identity")]
    public async Task A_document_the_browser_already_has_is_not_sent_again(string encoding)
    {
        var first = await SendAsync(tag: null);
        var second = await SendAsync(first.Headers.ETag!.ToString());
        var changed = await SendAsync("W/\"other\"");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(first.Headers.CacheControl!.NoCache);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
        Assert.Empty(await second.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        async Task<HttpResponseMessage> SendAsync(string? tag)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/finance/cache/all");
            request.Headers.Add("Accept-Encoding", encoding);
            if (tag is not null) request.Headers.Add("If-None-Match", tag);
            return await client.SendAsync(request);
        }
    }

    [Theory]
    [InlineData("/finance/metals")]
    [InlineData("/finance/metals/GOLD")]
    [InlineData("/finance/symbol/gc=f")]
    public async Task The_latest_prices_need_no_database(string path)
    {
        var answer = await GetAsync(path);
        var asset = answer.ValueKind == JsonValueKind.Array ? answer[0] : answer;

        Assert.Equal("GC=F", asset.GetProperty("symbol").GetString());
        Assert.Equal(105.5, asset.GetProperty("latest").GetProperty("close").GetDouble());
    }

    [Theory]
    [InlineData("/finance/cache/gc=f")]
    [InlineData("/finance/overview/gc=f")]
    public async Task Upper_and_lower_case_do_not_matter_in_a_symbol(string path) =>
        Assert.Equal("GC=F", (await GetAsync(path)).GetProperty("symbol").GetString());

    [Theory]
    [InlineData("/finance/last-updated")]
    [InlineData("/finance/dividends")]
    [InlineData("/finance/history/all")]
    [InlineData("/finance/history/year/2020")]
    public async Task Without_the_database_the_answer_is_503_and_readable_by_websites(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Origin", "https://website.example");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(["*"], response.Headers.GetValues("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("/finance/cache/NOPE", 404, "No cached data for symbol 'NOPE'.")]
    [InlineData("/finance/metals/tin", 404, "Precious metal 'tin' not tracked.")]
    [InlineData("/finance/history/range?from=2026-02-01&to=2026-01-01", 400, "'from' must be less than or equal to 'to'.")]
    [InlineData("/finance/overview/GC=F?from=2026-02-01&to=2026-01-01", 400, "'from' must be less than or equal to 'to'.")]
    [InlineData("/finance/metals/gold/history?from=2026-02-01&to=2026-01-01", 400, "'from' must be less than or equal to 'to'.")]
    [InlineData("/nothing-here", 404, "Not Found")]
    public async Task Errors_have_a_detail(string path, int statusCode, string detail)
    {
        var response = await client.GetAsync(path);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(statusCode, (int)response.StatusCode);
        Assert.Equal(detail, answer.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("/finance/history/range?from=2026-02-01")]
    [InlineData("/finance/history/range?from=x&to=y")]
    [InlineData("/finance/metals/gold/history?from=x")]
    [InlineData("/finance/history/all?limit=0")]
    [InlineData("/finance/history/year/1200")]
    public async Task Wrong_parameters_are_422(string path) =>
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync(path)).StatusCode);

    [Theory]
    [InlineData("/health")]
    [InlineData("/nothing-here")]
    [InlineData("/finance/last-updated")] // an error, which removes the headers set before it
    public async Task Every_answer_has_the_security_headers(string path)
    {
        var response = await client.GetAsync(path);

        Assert.Equal(["nosniff"], response.Headers.GetValues("X-Content-Type-Options"));
        Assert.Equal(["DENY"], response.Headers.GetValues("X-Frame-Options"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-key")]
    public async Task Admin_endpoints_need_the_right_key(string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/finance/admin/cache/details");
        if (key is not null) request.Headers.Add("X-Admin-Key", key);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Admin_endpoints_accept_the_right_key()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/finance/admin/cache/details");
        request.Headers.Add("X-Admin-Key", "right-key");

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Every_admin_address_is_protected()
    {
        var document = await GetAsync("/openapi.json");
        var adminPaths = document.GetProperty("paths").EnumerateObject()
            .Where(path => path.Name.Contains("/admin/") || path.Name.StartsWith("/finance/logs")).ToList();

        Assert.Equal(17, adminPaths.Count);
        foreach (var path in adminPaths)
            foreach (var method in path.Value.EnumerateObject())
            {
                using var request = new HttpRequestMessage(new HttpMethod(method.Name.ToUpperInvariant()), path.Name.Replace("{symbol}", "X"));
                Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
            }
    }

    private Task<JsonElement> GetAsync(string path) => client.GetFromJsonAsync<JsonElement>(path);
}

public sealed class SettingsTests
{
    [Theory]
    [InlineData("Randata:HistoryYears", "0")]
    [InlineData("Randata:FullDownloadCycleDays", "0")]
    [InlineData("Randata:RequestsPerMinute", "0")]
    public void A_dangerous_setting_stops_the_start(string setting, string value)
    {
        using var factory = new ApiTests.ApiFactory().WithWebHostBuilder(builder => builder.UseSetting(setting, value));
        Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
    }
}

/// <summary>An API that has not reached its database yet. Empty answers would look as if nothing were tracked.</summary>
public sealed class NotLoadedApiTests(ApiTests.ApiFactory factory) : IClassFixture<ApiTests.ApiFactory>
{
    [Theory]
    [InlineData("/finance/assets")]
    [InlineData("/finance/stocks")]
    [InlineData("/finance/stocks/NVDA")]
    [InlineData("/finance/overview")]
    [InlineData("/finance/overview/NVDA")]
    [InlineData("/finance/cache/all")]
    [InlineData("/health/data")]
    public async Task Before_the_first_load_the_answer_is_503(string path) =>
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await factory.CreateClient().GetAsync(path)).StatusCode);

    [Theory]
    [InlineData("/health")]
    [InlineData("/finance/cache/status")]
    public async Task The_status_is_always_there(string path) =>
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().GetAsync(path)).StatusCode);
}
