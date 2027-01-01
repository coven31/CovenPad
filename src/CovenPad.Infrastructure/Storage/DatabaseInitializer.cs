using Microsoft.Data.Sqlite;

namespace CovenPad.Infrastructure.Storage;

public static class DatabaseInitializer
{
    public const int CurrentVersion = 2;

    /// <summary>
    /// Expected key columns per table. If an existing database contains any of these
    /// tables with an incompatible schema,
    /// it is considered foreign and is backed up (not deleted) before creating a fresh one.
    /// </summary>
    private static readonly Dictionary<string, string[]> RequiredColumns = new()
    {
        ["Settings"] = new[] { "Key", "Value", "UpdatedAt" },
        ["Devices"] = new[] { "Id", "DisplayName", "CreatedAt", "PermissionsJson" },
        ["Transfers"] = new[] { "Id", "DeviceId", "CreatedAt", "SizeBytes", "State" },
        ["TextMessages"] = new[] { "Id", "Content", "CreatedAt" },
        ["TimerState"] = new[] { "Id", "EndsAt" },
    };

    /// <summary>
    /// If the database file contains a future or incompatible schema, move it aside as a
    /// timestamped backup so a fresh schema can be created. Older known schemas are migrated
    /// in place. Never deletes user data.
    /// </summary>
    public static void BackupForeignDatabaseIfNeeded(string dbPath, Action<string>? log = null)
    {
        if (!File.Exists(dbPath)) return;
        SqliteConnection? connection = null;
        try
        {
            // Pooling=False so Dispose fully releases the file lock before File.Move.
            connection = new SqliteConnection($"Data Source={dbPath};Mode=ReadWrite;Pooling=False");
            connection.Open();

            int userVersion;
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "PRAGMA user_version;";
                userVersion = Convert.ToInt32(cmd.ExecuteScalar());
            }

            int tableCount;
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';";
                tableCount = Convert.ToInt32(cmd.ExecuteScalar());
            }

            // Column check (case-insensitive) for our known tables.
            bool columnMismatch = false;
            foreach (var (table, columns) in RequiredColumns)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND lower(name)=lower('{table}');";
                if (Convert.ToInt32(cmd.ExecuteScalar()) == 0) continue; // table doesn't exist -> will be created
                foreach (var col in columns)
                {
                    cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE lower(name)=lower('{col}');";
                    if (Convert.ToInt32(cmd.ExecuteScalar()) == 0) { columnMismatch = true; break; }
                }
                if (columnMismatch) break;
            }

            var foreign = tableCount > 0 && (userVersion > CurrentVersion || columnMismatch);
            log?.Invoke($"DB check: user_version={userVersion}, tables={tableCount}, columnMismatch={columnMismatch}, foreign={foreign}");

            connection.Close();
            connection.Dispose();
            connection = null;

            if (foreign)
            {
                var backup = $"{dbPath}.legacy-{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Move(dbPath, backup);
                foreach (var ext in new[] { "-wal", "-shm" })
                    if (File.Exists(dbPath + ext)) File.Move(dbPath + ext, backup + ext);
                log?.Invoke($"Foreign database backed up to {backup}");
            }
        }
        catch (Exception ex)
        {
            connection?.Dispose();
            log?.Invoke($"DB backup check failed: {ex.Message}");
        }
    }

    public static void Initialize(SqliteConnectionFactory factory)
    {
        using var connection = factory.CreateConnection();
        Initialize(connection);
    }

    public static async Task InitializeAsync(SqliteConnectionFactory factory, CancellationToken ct = default)
    {
        await using var connection = await factory.CreateConnectionAsync(ct);
        await InitializeAsync(connection, ct);
    }

    public static void Initialize(SqliteConnection connection)
    {
        var version = ConfigureAndGetVersion(connection);
        // CREATE IF NOT EXISTS also restores missing tables in partial v1 databases.
        // The performance index is compatible with v2; a downgrade must retain this database.
        using var schema = connection.CreateCommand();
        schema.CommandText = EnsureSchema;
        schema.ExecuteNonQuery();
        if (version < 2) MigrateToV2(connection);
        if (version < CurrentVersion)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"PRAGMA user_version = {CurrentVersion};";
            cmd.ExecuteNonQuery();
        }
    }

    public static async Task InitializeAsync(SqliteConnection connection, CancellationToken ct = default)
    {
        var version = ConfigureAndGetVersion(connection);
        await using var schema = connection.CreateCommand();
        schema.CommandText = EnsureSchema;
        await schema.ExecuteNonQueryAsync(ct);
        if (version < 2) await MigrateToV2Async(connection, ct);
        if (version < CurrentVersion)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"PRAGMA user_version = {CurrentVersion};";
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static int ConfigureAndGetVersion(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        // WAL persists in the database. Set it before migrations, not on every pooled connection.
        cmd.CommandText = "PRAGMA journal_mode = WAL;";
        cmd.ExecuteNonQuery();
        cmd.CommandText = "PRAGMA user_version;";
        var result = cmd.ExecuteScalar();
        return result is null ? 0 : Convert.ToInt32(result);
    }

    private static void MigrateToV2(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        if (!ColumnExists(connection, "Devices", "InstallationId"))
        {
            cmd.CommandText = "ALTER TABLE Devices ADD COLUMN InstallationId TEXT;";
            cmd.ExecuteNonQuery();
        }
        if (!ColumnExists(connection, "Devices", "ClientPlatform"))
        {
            cmd.CommandText = "ALTER TABLE Devices ADD COLUMN ClientPlatform TEXT;";
            cmd.ExecuteNonQuery();
        }
        if (!ColumnExists(connection, "Devices", "DeletedAt"))
        {
            cmd.CommandText = "ALTER TABLE Devices ADD COLUMN DeletedAt INTEGER;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_Devices_InstallationId ON Devices(InstallationId);";
        cmd.ExecuteNonQuery();
    }

    private static async Task MigrateToV2Async(SqliteConnection connection, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        if (!await ColumnExistsAsync(connection, "Devices", "InstallationId", ct))
        {
            cmd.CommandText = "ALTER TABLE Devices ADD COLUMN InstallationId TEXT;";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        if (!await ColumnExistsAsync(connection, "Devices", "ClientPlatform", ct))
        {
            cmd.CommandText = "ALTER TABLE Devices ADD COLUMN ClientPlatform TEXT;";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        if (!await ColumnExistsAsync(connection, "Devices", "DeletedAt", ct))
        {
            cmd.CommandText = "ALTER TABLE Devices ADD COLUMN DeletedAt INTEGER;";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_Devices_InstallationId ON Devices(InstallationId);";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static bool ColumnExists(SqliteConnection connection, string table, string column)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE lower(name)=lower('{column}');";
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    private static async Task<bool> ColumnExistsAsync(SqliteConnection connection, string table, string column, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE lower(name)=lower('{column}');";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    private const string EnsureSchema = """
            CREATE TABLE IF NOT EXISTS Settings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL,
                UpdatedAt INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Devices (
                Id TEXT PRIMARY KEY,
                DisplayName TEXT NOT NULL,
                CreatedAt INTEGER NOT NULL,
                LastSeenAt INTEGER,
                RevokedAt INTEGER,
                PermissionsJson TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Transfers (
                Id TEXT PRIMARY KEY,
                DeviceId TEXT NOT NULL,
                Direction TEXT NOT NULL,
                OriginalName TEXT NOT NULL,
                StorageName TEXT,
                SizeBytes INTEGER NOT NULL,
                ReceivedBytes INTEGER NOT NULL,
                State TEXT NOT NULL,
                ContentType TEXT,
                Sha256 TEXT,
                CreatedAt INTEGER NOT NULL,
                CompletedAt INTEGER,
                ErrorCode TEXT,
                ChunkSize INTEGER NOT NULL DEFAULT 4194304,
                FOREIGN KEY (DeviceId) REFERENCES Devices(Id)
            );
            CREATE TABLE IF NOT EXISTS TransferChunks (
                TransferId TEXT NOT NULL,
                ChunkIndex INTEGER NOT NULL,
                ReceivedAt INTEGER NOT NULL,
                PRIMARY KEY (TransferId, ChunkIndex),
                FOREIGN KEY (TransferId) REFERENCES Transfers(Id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS TextMessages (
                Id TEXT PRIMARY KEY,
                DeviceId TEXT NOT NULL,
                Direction TEXT NOT NULL,
                Content TEXT NOT NULL,
                CreatedAt INTEGER NOT NULL,
                Pinned INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS TimerState (
                Id TEXT PRIMARY KEY,
                ActionType TEXT NOT NULL,
                CreatedAt INTEGER NOT NULL,
                EndsAt INTEGER NOT NULL,
                Status TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_Transfers_CreatedAt ON Transfers(CreatedAt DESC);
            CREATE INDEX IF NOT EXISTS IX_Transfers_DeviceRecent
                ON Transfers(DeviceId, (State IN ('Completed','Cancelled','Failed')), CreatedAt DESC);
            DROP INDEX IF EXISTS IX_Transfers_DeviceId;
            CREATE INDEX IF NOT EXISTS IX_TextMessages_CreatedAt ON TextMessages(CreatedAt DESC);
            """;
}
