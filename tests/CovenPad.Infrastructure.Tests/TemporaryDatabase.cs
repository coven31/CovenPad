using CovenPad.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace CovenPad.Infrastructure.Tests;

/// <summary>One private directory and SQLite pool per test, including sidecars and any transfers.</summary>
internal sealed class TemporaryDatabase : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("covenpad_test_").FullName;
    public SqliteConnectionFactory Factory { get; }

    public TemporaryDatabase() => Factory = new SqliteConnectionFactory(Path.Combine(Root, "test.db"));

    public void Dispose()
    {
        // Disposing the last user of a pooled database can still leave Windows handles open.
        // Only release this test's pool; other tests may be executing queries in parallel.
        if (File.Exists(Factory.DatabasePath))
        {
            using var connection = Factory.CreateConnection();
            SqliteConnection.ClearPool(connection);
        }
        Directory.Delete(Root, recursive: true);
    }
}
