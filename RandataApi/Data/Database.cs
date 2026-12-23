using System.Diagnostics;
using MySqlConnector;

namespace RandataApi.Data;

/// <summary>The database could not be reached or refused the login.</summary>
public sealed class DatabaseUnavailableException(Exception cause) : Exception("The database is unavailable: " + cause.Message, cause);

/// <summary>
/// Opens connections to the Randata database. The connection string comes from the settings
/// ("ConnectionStrings:Randata") and never lives in git. All SQL is in the *Store classes of this
/// folder, so moving to another database only touches this folder.
/// </summary>
public sealed class Database(IConfiguration configuration, ILogger<Database> logger)
{
    public const string ConnectionStringName = "Randata";

    public string ConnectionString => configuration.GetConnectionString(ConnectionStringName) ?? "";

    public async Task<MySqlConnection> OpenAsync()
    {
        var connection = new MySqlConnection(ConnectionString);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await connection.OpenAsync();
            return connection;
        }
        catch (Exception error)
        {
            await connection.DisposeAsync();
            logger.LogError("No connection to database server '{Server}' after {ElapsedMs} ms: {Error}",
                connection.DataSource, stopwatch.ElapsedMilliseconds, error.Message);
            throw new DatabaseUnavailableException(error);
        }
    }
}
