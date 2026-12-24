using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Tests;

/// <summary>Everything between the endpoints and the database, with all SQL statements. Every test has its own database.</summary>
public sealed class DatabaseTests : IDisposable
{
    private readonly DatabaseApi api = new();
    private readonly DateOnly today = UtcClock.Today;

    public void Dispose() => api.Dispose();

    [DatabaseFact]
    public async Task A_new_asset_gets_its_details_from_yahoo_and_its_history()
    {
        api.Yahoo.Bars["AAPL"] = Walk(400);
        using var client = api.CreateAdminClient();

        var answer = await PostAsync(client, "/finance/admin/assets/onboard", new { symbol = " aapl " });
        var again = await client.PostAsJsonAsync("/finance/admin/assets/onboard", new { symbol = "AAPL" });
        var unknown = await client.PostAsJsonAsync("/finance/admin/assets/onboard", new { symbol = "NOPE" });

        Assert.Equal("AAPL", answer.GetProperty("asset").GetProperty("symbol").GetString());
        Assert.Equal(400, answer.GetProperty("rows_written").GetInt32());
        Assert.Equal("1980-12-12", answer.GetProperty("asset").GetProperty("inception_date").GetString());
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);

        var stock = await client.GetFromJsonAsync<JsonElement>("/finance/stocks/aapl");
        Assert.Equal("USD", stock.GetProperty("currency").GetString());
        Assert.Equal($"{today:yyyy-MM-dd}", stock.GetProperty("latest").GetProperty("date").GetString());
        Assert.Equal(400, (await client.GetFromJsonAsync<JsonElement>("/finance/stocks/aapl/history")).GetProperty("count").GetInt32());
    }

    [DatabaseFact]
    public async Task Properties_can_be_changed_and_removed_but_not_hide_a_field()
    {
        api.Yahoo.Bars["AAPL"] = Walk(5);
        using var client = api.CreateAdminClient();
        await PostAsync(client, "/finance/admin/assets/onboard", new { symbol = "AAPL" });

        var changed = await client.PatchAsJsonAsync("/finance/admin/assets/AAPL", new { name = "Apple", properties = new { region = "US", currency = (string?)null } });
        var refused = await client.PatchAsJsonAsync("/finance/admin/assets/AAPL", new { properties = new { close = 1 } });

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(
            """[{"symbol":"AAPL","name":"Apple","region":"US"}]""",
            (await client.GetFromJsonAsync<JsonElement>("/finance/assets")).GetProperty("stocks").GetRawText());
    }

    [DatabaseFact]
    public async Task Missing_details_are_filled_in_but_never_overwritten()
    {
        AddAsset("EMPTY", properties: null);
        AddAsset("KNOWN", properties: """{"currency":"GBp"}""", inceptionDate: new DateOnly(2001, 2, 3));
        var assetStore = api.Services.GetRequiredService<AssetStore>();

        foreach (var symbol in new[] { "EMPTY", "KNOWN" })
            await assetStore.FillMissingDetailsAsync(symbol, "USD", new DateOnly(1990, 1, 1));
        await assetStore.FillMissingDetailsAsync("EMPTY", null, null);

        var assets = (await assetStore.GetAllAsync()).ToDictionary(asset => asset.Symbol);
        Assert.Equal("USD", assets["EMPTY"].Properties["currency"].GetString());
        Assert.Equal(new DateOnly(1990, 1, 1), assets["EMPTY"].InceptionDate);
        Assert.Equal("GBp", assets["KNOWN"].Properties["currency"].GetString());
        Assert.Equal(new DateOnly(2001, 2, 3), assets["KNOWN"].InceptionDate);
    }

    [DatabaseFact]
    public async Task The_nightly_ingestion_updates_memory_and_deletes_old_rows()
    {
        AddAsset("AAPL");
        api.Yahoo.Bars["AAPL"] = Walk(30);
        await StoreAsync("AAPL", [SampleBars.Bar(new DateOnly(2001, 1, 1), 5), .. Walk(30).Take(20)]);
        api.Execute("INSERT INTO dividends VALUES ('AAPL', '2001-01-01', 1)");
        api.Execute("INSERT INTO api_logs (recorded_at, message) VALUES ('2001-01-01', 'old')");

        Assert.True(await RunIfMissingAsync());

        Assert.Equal(30, api.Query<int>("SELECT COUNT(*) FROM daily_prices").Single());
        Assert.Equal(0, api.Query<int>("SELECT COUNT(*) FROM dividends").Single());
        Assert.Equal(
            ["Daily ingestion started.", "Daily ingestion finished in 0.0 minutes: 1 symbols, 18 rows written, 0 failed; 3 old rows deleted."],
            api.Query<string>("SELECT message FROM api_logs ORDER BY id"), new RowsWrittenComparer());
        Assert.Equal(today, api.Services.GetRequiredService<PriceCache>().Histories["AAPL"][^1].Date);
    }

    [DatabaseFact]
    public async Task A_finished_run_is_not_repeated()
    {
        AddAsset("AAPL");
        api.Yahoo.Bars["AAPL"] = Walk(30);
        await RunIfMissingAsync();
        var requests = api.Yahoo.Requests;

        Assert.True(await RunIfMissingAsync());
        Assert.Equal(requests, api.Yahoo.Requests);
    }

    [DatabaseFact]
    public async Task A_blocked_run_stops_early_and_is_given_up_after_some_attempts()
    {
        for (var number = 0; number < 20; number++) AddAsset($"S{number}");
        api.Yahoo.IsBlocking = true;

        for (var attempt = 1; attempt <= NightlyIngestion.MaxAttempts; attempt++) Assert.False(await RunIfMissingAsync());
        var requests = api.Yahoo.Requests;

        Assert.True(await RunIfMissingAsync());
        Assert.Equal(requests, api.Yahoo.Requests);
        Assert.Equal(NightlyIngestion.MaxAttempts * 5 * 6, requests); // 5 symbols, 6 requests each
        Assert.Equal(NightlyIngestion.MaxAttempts, api.Query<int>(
            "SELECT COUNT(*) FROM api_logs WHERE message LIKE 'Daily ingestion failed%stopped after 5 failures in a row%'").Single());
    }

    [DatabaseFact]
    public async Task A_run_that_was_interrupted_continues_with_the_symbols_it_did_not_reach()
    {
        foreach (var symbol in new[] { "FIRST", "SECOND", "THIRD" })
        {
            AddAsset(symbol);
            await StoreAsync(symbol, Walk(30).SkipLast(2).ToList());
            api.Yahoo.Bars[symbol] = Walk(30);
        }
        using var stoppingApp = new StoppingApp();
        api.Yahoo.OnRequest = number =>
        {
            if (number == 2) stoppingApp.StopApplication();
        };

        Assert.False(await RunIfMissingAsync(ActivatorUtilities.CreateInstance<BulkJobs>(api.Services, stoppingApp)));

        Assert.Equal(["FIRST"], UpdatedSymbols());
        Assert.StartsWith("Daily ingestion stopped", api.Query<string>("SELECT message FROM api_logs ORDER BY id DESC LIMIT 1").Single());

        var requestsBefore = api.Yahoo.Requests;
        Assert.True(await RunIfMissingAsync());

        Assert.Equal(["FIRST", "SECOND", "THIRD"], UpdatedSymbols());
        Assert.Equal("SECOND", api.Yahoo.Symbols[requestsBefore]);

        List<string> UpdatedSymbols() => api.Query<string>("SELECT symbol FROM daily_prices WHERE date = @today ORDER BY symbol", new { today });
    }

    [DatabaseFact]
    public async Task Unknown_symbols_do_not_stop_a_run()
    {
        for (var number = 0; number < 8; number++) AddAsset($"GONE{number}");
        AddAsset("AAPL");
        api.Yahoo.Bars["AAPL"] = Walk(30);

        Assert.True(await RunIfMissingAsync());

        Assert.Equal(30, api.Query<int>("SELECT COUNT(*) FROM daily_prices").Single());
        Assert.Contains("8 failed (GONE0", api.Query<string>("SELECT message FROM api_logs WHERE message LIKE 'Daily ingestion finished%'").Single());
    }

    [DatabaseFact]
    public async Task A_newest_bar_that_turns_out_to_be_a_spike_is_deleted()
    {
        var bars = Walk(100);
        var wrongBar = bars[^2].Scale(1.5);
        await StoreAsync("AAPL", [.. bars.SkipLast(2), wrongBar]);
        api.Yahoo.Bars["AAPL"] = [.. bars.SkipLast(2), wrongBar, bars[^1]];

        await api.Services.GetRequiredService<SymbolIngestion>().UpdateAsync("AAPL");

        Assert.Empty(api.Query<int>("SELECT 1 FROM daily_prices WHERE date = @Date", new { wrongBar.Date }));
        Assert.Equal(99, api.Query<int>("SELECT COUNT(*) FROM daily_prices").Single());
    }

    [DatabaseFact]
    public async Task A_split_downloads_the_full_history_again()
    {
        var bars = Walk(100);
        await StoreAsync("AAPL", bars.SkipLast(1).ToList());
        api.Yahoo.Bars["AAPL"] = bars.ConvertAll(bar => bar.Scale(0.5));

        await api.Services.GetRequiredService<SymbolIngestion>().UpdateAsync("AAPL");

        Assert.Equal(bars[0].Close!.Value / 2, api.Query<double>("SELECT close FROM daily_prices ORDER BY date LIMIT 1").Single(), 5);
    }

    [DatabaseFact]
    public async Task A_dividend_changes_the_earlier_closes_but_not_the_real_ones()
    {
        AddAsset("AAPL");
        var bars = Walk(100);
        await StoreAsync("AAPL", bars.SkipLast(1).ToList());
        api.Yahoo.Bars["AAPL"] = bars;
        api.Yahoo.Dividends.Add(new Dividend("AAPL", today, bars[^2].RealClose!.Value * 0.02));

        await api.Services.GetRequiredService<SymbolIngestion>().UpdateAsync("AAPL");
        await api.Services.GetRequiredService<DataLoader>().LoadAsync();

        using var client = api.CreateAdminClient();
        var day = bars[0].Date;
        var fromHistory = (await client.GetFromJsonAsync<JsonElement>("/finance/stocks/AAPL/history")).GetProperty("history")[0];
        var fromRange = (await client.GetFromJsonAsync<JsonElement>($"/finance/history/range?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}")).GetProperty("data")[0];
        foreach (var bar in new[] { fromHistory, fromRange })
        {
            Assert.Equal(98, bar.GetProperty("close").GetDouble());
            Assert.Equal(100, bar.GetProperty("real_close").GetDouble());
        }
        var closes = await client.GetFromJsonAsync<JsonElement>("/finance/overview/AAPL");
        Assert.Equal(98, closes.GetProperty("close")[0].GetDouble());
        Assert.Equal(100, closes.GetProperty("real_close")[0].GetDouble());
        var year = (await client.GetFromJsonAsync<JsonElement>($"/finance/history/year/{day.Year}")).GetProperty("symbols").GetProperty("AAPL");
        Assert.Equal(98, year.GetProperty("close")[0].GetDouble());
        Assert.Equal(100, year.GetProperty("real_close")[0].GetDouble());
        var overview = (await client.GetFromJsonAsync<JsonElement>("/finance/overview")).GetProperty("assets")[0];
        Assert.Equal(bars.Max(bar => bar.High!.Value), overview.GetProperty("high_52w").GetDouble(), 2);
        Assert.Equal(bars.Min(bar => bar.Low!.Value), overview.GetProperty("low_52w").GetDouble(), 2);
    }

    [DatabaseFact]
    public async Task The_ingestion_completes_bars_from_before_the_real_close_existed()
    {
        AddAsset("AAPL");
        var bars = Walk(400);
        await StoreAsync("AAPL", bars.ConvertAll(bar => bar with { RealClose = null }));
        api.Yahoo.Bars["AAPL"] = bars;

        Assert.True(await RunIfMissingAsync());

        Assert.Equal(400, api.Query<int>("SELECT COUNT(real_close) FROM daily_prices").Single());
        Assert.Empty(await api.Services.GetRequiredService<PriceStore>().GetSymbolsWithoutRealCloseAsync());
    }

    [DatabaseFact]
    public async Task A_stored_day_that_yahoo_moved_to_another_day_is_deleted()
    {
        var bars = Walk(30);
        await StoreAsync("EURUSD=X", bars);
        api.Yahoo.Bars["EURUSD=X"] = [.. bars.SkipLast(3), .. bars.TakeLast(2)];

        await api.Services.GetRequiredService<SymbolIngestion>().UpdateAsync("EURUSD=X");

        Assert.Equal(29, api.Query<int>("SELECT COUNT(*) FROM daily_prices").Single());
        Assert.Empty(api.Query<int>("SELECT 1 FROM daily_prices WHERE date = @Date", new { bars[^3].Date }));
    }

    [DatabaseFact]
    public async Task A_day_without_a_close_yet_keeps_its_stored_bar()
    {
        var bars = Walk(30);
        await StoreAsync("AAPL", bars);
        api.Yahoo.Bars["AAPL"] = [.. bars.SkipLast(1), new PriceBar(today, null, null, null, null, null, null)];

        await api.Services.GetRequiredService<SymbolIngestion>().UpdateAsync("AAPL");

        Assert.Equal(30, api.Query<int>("SELECT COUNT(*) FROM daily_prices").Single());
        Assert.Empty(api.Query<string>("SELECT message FROM api_logs"));
    }

    [DatabaseFact]
    public async Task An_incomplete_answer_of_yahoo_deletes_nothing()
    {
        var bars = Walk(400);
        await StoreAsync("AAPL", bars);
        api.Yahoo.Bars["AAPL"] = [.. bars.Take(100), .. bars.TakeLast(100)];

        await api.Services.GetRequiredService<SymbolIngestion>().BackfillAsync("AAPL");

        Assert.Equal(400, api.Query<int>("SELECT COUNT(*) FROM daily_prices").Single());
        Assert.StartsWith("Yahoo did not confirm 200 stored bars of AAPL.", api.Query<string>("SELECT message FROM api_logs").Single());
    }

    [DatabaseFact]
    public async Task A_history_can_be_limited_to_a_period()
    {
        AddAsset("AAPL");
        await StoreAsync("AAPL", Walk(30));
        await api.Services.GetRequiredService<DataLoader>().LoadAsync();
        using var client = api.CreateAdminClient();

        foreach (var path in new[] { "/finance/stocks/AAPL/history", "/finance/symbol/AAPL/history", "/finance/overview/AAPL" })
        {
            Assert.Equal(30, await CountAsync(client, path));
            Assert.Equal(5, await CountAsync(client, $"{path}?from={today.AddDays(-4):yyyy-MM-dd}"));
            Assert.Equal(26, await CountAsync(client, $"{path}?to={today.AddDays(-4):yyyy-MM-dd}"));
            Assert.Equal(3, await CountAsync(client, $"{path}?from={today.AddDays(-6):yyyy-MM-dd}&to={today.AddDays(-4):yyyy-MM-dd}"));
            Assert.Equal(0, await CountAsync(client, $"{path}?to=2001-01-01"));
        }
        foreach (var path in new[] { "/finance/stocks/NOPE/history", "/finance/symbol/NOPE/history", "/finance/overview/NOPE" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
    }

    [DatabaseFact]
    public async Task An_outage_of_the_database_keeps_the_prices_and_ends_by_itself()
    {
        AddAsset("AAPL");
        await StoreAsync("AAPL", Walk(30));
        var loader = api.Services.GetRequiredService<DataLoader>();
        Assert.True(await loader.LoadAsync());
        using var client = api.CreateAdminClient();

        api.SetDatabaseReachable(false);
        Assert.False(await loader.LoadAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/finance/stocks")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/finance/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/finance/stocks/AAPL/history")).StatusCode);

        api.SetDatabaseReachable(true);
        Assert.True(await loader.LoadAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/finance/stocks/AAPL/history")).StatusCode);
    }

    [DatabaseFact]
    public async Task Every_answer_that_reads_the_database_works()
    {
        AddAsset("AAPL");
        await StoreAsync("AAPL", Walk(800));
        await api.Services.GetRequiredService<DataLoader>().LoadAsync();
        using var client = api.CreateAdminClient();

        Assert.Equal(800, await CountAsync(client, "/finance/history/all"));
        Assert.Equal(7, await CountAsync(client, "/finance/history/all?limit=7"));
        Assert.Equal(31, await CountAsync(client, $"/finance/history/range?from={today.AddDays(-700):yyyy-MM-dd}&to={today.AddDays(-670):yyyy-MM-dd}"));
        Assert.Equal(DateTime.IsLeapYear(today.Year - 1) ? 366 : 365, await CountAsync(client, $"/finance/history/year/{today.Year - 1}"));
        Assert.Equal(800, await CountAsync(client, "/finance/overview/AAPL"));
        Assert.Equal(0, await CountAsync(client, "/finance/logs"));
        Assert.Equal(0, await CountAsync(client, "/finance/logs/all"));
        var lastUpdated = await client.GetFromJsonAsync<JsonElement>("/finance/last-updated");
        Assert.Equal($"{today:yyyy-MM-dd}", lastUpdated[0].GetProperty("last_date").GetString());
    }

    [DatabaseFact]
    public async Task A_request_is_logged_with_its_website_and_shown_to_the_admin()
    {
        await api.Server.SendAsync(context =>
        {
            context.Request.Path = "/finance/stocks/NOPE";
            context.Request.Headers.Origin = "https://barretobit.github.io";
            context.Request.Headers.UserAgent = "Browser";
            context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:8.8.8.8");
        });
        await WaitForRequestLogAsync(rows: 1);

        using var client = api.CreateAdminClient();
        var request = (await client.GetFromJsonAsync<JsonElement>("/finance/admin/requests")).GetProperty("requests")[0];
        Assert.Equal("/finance/stocks/NOPE", request.GetProperty("path").GetString());
        Assert.Equal(404, request.GetProperty("status_code").GetInt32());
        Assert.Equal("8.8.8.8", request.GetProperty("client_address").GetString());

        var source = (await client.GetFromJsonAsync<JsonElement>("/finance/admin/requests/sources")).GetProperty("sources")[0];
        Assert.Equal("https://barretobit.github.io", source.GetProperty("source").GetString());
        Assert.Equal("Browser", source.GetProperty("user_agent").GetString());
        Assert.Equal(1, source.GetProperty("requests").GetInt32());
    }

    [DatabaseFact]
    public async Task The_request_log_has_a_daily_limit_and_forgets_old_rows()
    {
        api.Execute("INSERT INTO request_logs (recorded_at, method, path, status_code, duration_ms) VALUES ('2001-01-01', 'GET', '/old', 200, 1)");
        var options = Options.Create(new RandataOptions { RequestLogRowsPerDay = 2, VisitorLocationsEnabled = false });
        using var writer = ActivatorUtilities.CreateInstance<RequestLogWriter>(api.Services, options);
        for (var number = 0; number < 5; number++)
            writer.Add(new RequestLogEntry { RecordedAt = DateTime.UtcNow, Method = "GET", Path = $"/{number}", StatusCode = 200 });

        await writer.StartAsync(CancellationToken.None);
        await WaitForRequestLogAsync(rows: 2);
        await writer.StopAsync(CancellationToken.None);

        Assert.Equal(["/0", "/1"], api.Query<string>("SELECT path FROM request_logs ORDER BY id"));
    }

    /// <summary>The log is written in the background.</summary>
    private async Task WaitForRequestLogAsync(int rows)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var paths = api.Query<string>("SELECT path FROM request_logs");
            if (paths.Count == rows && !paths.Contains("/old")) return;
            await Task.Delay(50);
        }
        Assert.Fail($"The request log did not get {rows} rows.");
    }

    /// <summary>One bar per day, the last one today.</summary>
    private List<PriceBar> Walk(int days)
    {
        var bars = SampleBars.RandomWalk(days);
        var shift = today.DayNumber - bars[^1].Date.DayNumber;
        return bars.ConvertAll(bar => bar with { Date = bar.Date.AddDays(shift) });
    }

    private void AddAsset(string symbol, string? properties = "{}", DateOnly? inceptionDate = null) => api.Execute(
        "INSERT INTO assets (symbol, name, asset_type, properties, inception_date) VALUES (@symbol, @symbol, 'stock', @properties, @inceptionDate)",
        new { symbol, properties, inceptionDate });

    private Task StoreAsync(string symbol, List<PriceBar> bars) =>
        api.Services.GetRequiredService<PriceStore>().SaveBarsAsync(symbol, bars);

    private Task<bool> RunIfMissingAsync(BulkJobs? bulkJobs = null) =>
        ActivatorUtilities.CreateInstance<NightlyIngestion>(api.Services, bulkJobs ?? api.Services.GetRequiredService<BulkJobs>())
            .RunIfMissingAsync(DateTime.UtcNow.AddMinutes(-5));

    private static async Task<int> CountAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("count").GetInt32();

    private static async Task<JsonElement> PostAsync(HttpClient client, string path, object body)
    {
        var response = await client.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed class StoppingApp : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource stopping = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => stopping.Cancel();

        public void Dispose() => stopping.Dispose();
    }

    /// <summary>The number of rows depends on whether today is the symbol's night for a full download.</summary>
    private sealed class RowsWrittenComparer : IEqualityComparer<string>
    {
        public bool Equals(string? left, string? right) => Normalize(left!) == Normalize(right!);

        public int GetHashCode(string text) => Normalize(text).GetHashCode();

        private static string Normalize(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\d+ rows written", "rows written");
    }
}
