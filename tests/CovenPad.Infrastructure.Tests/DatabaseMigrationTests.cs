using CovenPad.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace CovenPad.Infrastructure.Tests;

public sealed class DatabaseMigrationTests
{
    [Fact]
    public async Task V1Database_IsMigratedInPlaceWithoutDeletingRows()
    {
        using (var database = new TemporaryDatabase())
        {
            var factory = database.Factory;
            var path = factory.DatabasePath;
            using (var legacyConnection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                legacyConnection.Open();
                using var legacyCmd = legacyConnection.CreateCommand();
                legacyCmd.CommandText = """
                    CREATE TABLE Devices (
                        Id TEXT PRIMARY KEY,
                        DisplayName TEXT NOT NULL,
                        CreatedAt INTEGER NOT NULL,
                        LastSeenAt INTEGER,
                        RevokedAt INTEGER,
                        PermissionsJson TEXT NOT NULL
                    );
                    INSERT INTO Devices (Id, DisplayName, CreatedAt, PermissionsJson)
                    VALUES ('device-1', 'KeepMe', 1, '[]');
                    PRAGMA user_version = 1;
                    """;
                legacyCmd.ExecuteNonQuery();
            }

            DatabaseInitializer.BackupForeignDatabaseIfNeeded(path);
            DatabaseInitializer.Initialize(factory);

            using var connection = factory.CreateConnection();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT DisplayName, InstallationId, ClientPlatform, DeletedAt FROM Devices WHERE Id = 'device-1';";
            using var reader = cmd.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("KeepMe", reader.GetString(0));
            Assert.True(reader.IsDBNull(1));
            Assert.True(reader.IsDBNull(2));
            Assert.True(reader.IsDBNull(3));

            using var versionCmd = connection.CreateCommand();
            versionCmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(DatabaseInitializer.CurrentVersion, Convert.ToInt32(versionCmd.ExecuteScalar()));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".legacy-*"));

            var migrated = await new DeviceRepository(factory).GetByIdAsync("device-1");
            Assert.NotNull(migrated);
            Assert.True(migrated!.IsTrusted);
            Assert.Equal("KeepMe", migrated.DisplayName);
        }
    }
}
