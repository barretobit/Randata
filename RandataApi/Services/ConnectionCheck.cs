using System.Diagnostics;
using System.Net.Sockets;
using MySqlConnector;
using RandataApi.Data;

namespace RandataApi.Services;

public sealed record CheckResult(string Target, bool Success, long TotalMs, string? Error);

/// <summary>Finds out why the database cannot be reached: the network, the server or the login. Changes nothing.</summary>
public sealed class ConnectionCheck(Database database)
{
    // A public MySQL server that shows whether port 3306 works from this host at all. Nobody logs in to it.
    private const string ComparisonServer = "genome-euro-mysql.soe.ucsc.edu";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<object> RunAsync()
    {
        var settings = new MySqlConnectionStringBuilder(database.ConnectionString);
        var databaseServer = await CheckServerAsync(settings.Server, (int)settings.Port);
        var comparisonServer = await CheckServerAsync(ComparisonServer, 3306);
        var login = await MeasureAsync("Randata's own login", async () =>
        {
            await using var connection = await database.OpenAsync();
        });
        return new
        {
            Conclusion = Conclude(databaseServer.Success, comparisonServer.Success, login.Success),
            Checks = new { DatabaseServer = databaseServer, ComparisonMysqlServer = comparisonServer, RandataLogin = login },
        };
    }

    public static string Conclude(bool databaseServerAnswers, bool comparisonServerAnswers, bool loginWorks)
    {
        if (loginWorks) return "Randata reaches the database.";
        if (databaseServerAnswers) return "The database server answers, but Randata's login fails: see the randata_login error.";
        if (comparisonServerAnswers) return "Port 3306 works from this host, but the database server cannot be reached.";
        return "Neither MySQL server can be reached: port 3306 is probably blocked on the way out of this host.";
    }

    /// <summary>Connects and waits for the greeting every MySQL server sends first.</summary>
    private static Task<CheckResult> CheckServerAsync(string host, int port) => MeasureAsync($"{host}:{port}", async () =>
    {
        using var timeout = new CancellationTokenSource(Timeout);
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, timeout.Token);
        if (await client.GetStream().ReadAsync(new byte[1024], timeout.Token) == 0)
            throw new IOException("Closed by the other side before the greeting.");
    });

    private static async Task<CheckResult> MeasureAsync(string target, Func<Task> check)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await check();
            return new CheckResult(target, true, stopwatch.ElapsedMilliseconds, null);
        }
        catch (Exception error)
        {
            var reason = error is OperationCanceledException ? $"No answer within {Timeout.TotalSeconds} seconds." : error.Message;
            return new CheckResult(target, false, stopwatch.ElapsedMilliseconds, reason);
        }
    }
}
