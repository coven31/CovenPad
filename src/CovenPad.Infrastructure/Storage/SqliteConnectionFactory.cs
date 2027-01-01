using Microsoft.Data.Sqlite;

namespace CovenPad.Infrastructure.Storage;

public sealed class SqliteConnectionFactory
{
    private readonly string _connectionString;

    public SqliteConnectionFactory(string databasePath)
    {
        DatabasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            DefaultTimeout = 5
        }.ToString();
    }

    public string DatabasePath { get; }

    /// <summary>Check the actual database without creating a replacement for a missing file.</summary>
    public bool CheckHealth()
    {
        try
        {
            var options = new SqliteConnectionStringBuilder(_connectionString)
            {
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 2
            };
            using var connection = new SqliteConnection(options.ToString());
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT count(*) FROM sqlite_schema WHERE type = 'table'
                AND name IN ('Settings','Devices','Transfers','TransferChunks','TextMessages','TimerState');
                """;
            if (Convert.ToInt32(cmd.ExecuteScalar()) != 6) return false;
            cmd.CommandText = "PRAGMA quick_check(1);";
            return cmd.ExecuteScalar() is "ok";
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public SqliteConnection CreateConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public async Task<SqliteConnection> CreateConnectionAsync(CancellationToken ct = default)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
