using System.Globalization;
using System.Net;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using RandataApi.Models;

namespace RandataApi.Tests;

/// <summary>
/// Skipped unless RANDATA_TEST_DATABASE holds the connection to a MariaDB or MySQL server on this computer,
/// for example "Server=127.0.0.1;User ID=root".
/// </summary>
public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute()
    {
        if (DatabaseApi.ServerConnection is null) Skip = "RANDATA_TEST_DATABASE is not set.";
    }
}

/// <summary>The whole API with a database of its own, created from the scripts in /sql and deleted afterwards, and a made-up Yahoo.</summary>
public sealed class DatabaseApi : WebApplicationFactory<Program>
{
    public const string AdminKey = "right-key";

    private readonly string databaseName = $"randata_test_{Guid.NewGuid():N}";

    public static string? ServerConnection { get; } =
        Environment.GetEnvironmentVariable("RANDATA_TEST_DATABASE") is { Length: > 0 } connection ? connection : null;

    public FakeYahoo Yahoo { get; } = new();

    private string DatabaseConnection => $"{ServerConnection};Database={databaseName}";

    public DatabaseApi()
    {
        if (ServerConnection is null) return;
        // These tests create and delete databases: never on a real server.
        if (new MySqlConnectionStringBuilder(ServerConnection).Server is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException("RANDATA_TEST_DATABASE must be a server on this computer.");

        using var server = new MySqlConnection(ServerConnection);
        server.Execute($"CREATE DATABASE {databaseName} CHARACTER SET utf8mb4");
        foreach (var script in new[] { "create_assets_table", "create_daily_prices", "create_dividends_table", "create_api_logs", "create_request_logs" })
            Execute(File.ReadAllText(Path.Combine(SqlFolder(), script + ".sql")));
    }

    public void Execute(string sql, object? parameters = null)
    {
        using var connection = new MySqlConnection(DatabaseConnection);
        connection.Execute(sql, parameters);
    }

    public List<T> Query<T>(string sql, object? parameters = null)
    {
        using var connection = new MySqlConnection(DatabaseConnection);
        return connection.Query<T>(sql, parameters).AsList();
    }

    /// <summary>Points the running API to a server that does not exist, or back to the real one.</summary>
    public void SetDatabaseReachable(bool reachable) =>
        Services.GetRequiredService<IConfiguration>()["ConnectionStrings:Randata"] =
            reachable ? DatabaseConnection : "Server=127.0.0.1;Port=1;ConnectionTimeout=1";

    public HttpClient CreateAdminClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", AdminKey);
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Randata", DatabaseConnection);
        builder.UseSetting("Randata:AdminKey", AdminKey);
        builder.UseSetting("Randata:NightlyJobsEnabled", "false");
        builder.UseSetting("Randata:YahooRetrySeconds", "0");
        builder.UseSetting("Randata:VisitorLocationsEnabled", "false");
        builder.UseSetting("Randata:IngestionPace:DelaySeconds", "0");
        builder.UseSetting("Randata:IngestionPace:JitterSeconds", "0");
        builder.ConfigureTestServices(services =>
            services.AddSingleton(new HttpClient(Yahoo) { BaseAddress = new Uri("https://yahoo.test/") }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing || ServerConnection is null) return;
        using var server = new MySqlConnection(ServerConnection);
        server.Execute($"DROP DATABASE IF EXISTS {databaseName}");
    }

    private static string SqlFolder()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (Directory.Exists(Path.Combine(folder.FullName, "sql")))
                return Path.Combine(folder.FullName, "sql");
        throw new DirectoryNotFoundException("The sql folder was not found.");
    }
}

/// <summary>Answers like Yahoo, from the bars given to it.</summary>
public sealed class FakeYahoo : HttpMessageHandler
{
    public Dictionary<string, List<PriceBar>> Bars { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<Dividend> Dividends { get; } = [];

    public bool IsBlocking { get; set; }

    /// <summary>The symbol of every request.</summary>
    public List<string> Symbols { get; } = [];

    public int Requests => Symbols.Count;

    /// <summary>Called with the number of every request.</summary>
    public Action<int> OnRequest { get; set; } = _ => { };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var symbol = Uri.UnescapeDataString(request.RequestUri!.Segments[^1]);
        Symbols.Add(symbol);
        OnRequest(Requests);
        if (IsBlocking) return Answer(HttpStatusCode.TooManyRequests, "Too Many Requests");

        if (!Bars.TryGetValue(symbol, out var bars))
            return Answer(HttpStatusCode.NotFound, """{"chart":{"result":null,"error":{"code":"Not Found","description":"No data found"}}}""");

        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        var (start, end) = (long.Parse(query["period1"]!), long.Parse(query["period2"]!));
        var wanted = bars.Where(bar => Moment(bar) >= start && Moment(bar) < end).ToList();
        var dividends = Dividends
            .Where(dividend => dividend.Symbol == symbol && Moment(dividend.Date) >= start && Moment(dividend.Date) < end)
            .Select(dividend => FormattableString.Invariant(
                $$"""  "{{Moment(dividend.Date)}}":{"amount":{{dividend.Amount}},"date":{{Moment(dividend.Date)}}}  """));
        return Answer(HttpStatusCode.OK,
            $$$"""
            {"chart":{"result":[{
              "meta":{"symbol":"{{{symbol.ToUpperInvariant()}}}","currency":"USD","instrumentType":"EQUITY","longName":"{{{symbol}}} Inc.","firstTradeDate":345479400,"gmtoffset":0},
              "timestamp":[{{{string.Join(",", wanted.Select(Moment))}}}],
              "events":{"dividends":{ {{{string.Join(",", dividends)}}} }},
              "indicators":{"quote":[{"open":{{{List(bar => bar.Open)}}},"high":{{{List(bar => bar.High)}}},"low":{{{List(bar => bar.Low)}}},
                "close":{{{List(bar => bar.RealClose)}}},"volume":{{{List(bar => bar.Volume)}}} }]}}],"error":null}}
            """);

        string List(Func<PriceBar, double?> field) =>
            $"[{string.Join(",", wanted.Select(bar => field(bar)?.ToString(CultureInfo.InvariantCulture) ?? "null"))}]";
    }

    private static long Moment(PriceBar bar) => Moment(bar.Date);

    private static long Moment(DateOnly date) =>
        new DateTimeOffset(date.ToDateTime(new TimeOnly(14, 30)), TimeSpan.Zero).ToUnixTimeSeconds();

    private static Task<HttpResponseMessage> Answer(HttpStatusCode status, string body) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
}
