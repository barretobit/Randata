using System.Diagnostics;
using MySqlConnector;

namespace RandataApi.Data;

public sealed class DatabaseUnavailableException(string message, Exception? cause = null) : Exception(message, cause);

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
            throw new DatabaseUnavailableException("The database is unavailable: " + error.Message, error);
        }
    }
}
