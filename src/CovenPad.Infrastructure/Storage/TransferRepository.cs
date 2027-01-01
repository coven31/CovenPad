using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Validation;
using Microsoft.Data.Sqlite;

namespace CovenPad.Infrastructure.Storage;

public sealed class TransferRepository : ITransferRepository
{
    private readonly SqliteConnectionFactory _factory;

    public TransferRepository(SqliteConnectionFactory factory) => _factory = factory;

    // Reconcile partial uploads against committed chunk indexes once at startup
    // so the normal list and write paths can rely on the stored count without scanning chunks.
    public static async Task<int> ReconcileUploadsAsync(SqliteConnectionFactory factory, CancellationToken ct = default)
    {
        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            WITH progress AS MATERIALIZED (
                SELECT t.Id, coalesce(sum(min(t.ChunkSize, t.SizeBytes - c.ChunkIndex * t.ChunkSize)), 0) AS Bytes
                FROM Transfers t LEFT JOIN TransferChunks c ON c.TransferId = t.Id
                    AND c.ChunkIndex >= 0 AND c.ChunkIndex * t.ChunkSize < t.SizeBytes
                WHERE t.Direction = 'Upload' AND t.ChunkSize > 0
                    AND t.State IN ('Created','Queued','Uploading','Paused','Interrupted','Verifying')
                GROUP BY t.Id
            )
            UPDATE Transfers SET ReceivedBytes = p.Bytes FROM progress AS p
            WHERE Transfers.Id = p.Id AND Transfers.ReceivedBytes <> p.Bytes;
            """;
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<TransferInfo> CreateAsync(TransferInfo t, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Transfers (Id, DeviceId, Direction, OriginalName, StorageName, SizeBytes, ReceivedBytes, State, ContentType, Sha256, CreatedAt, CompletedAt, ErrorCode, ChunkSize)
            VALUES ($id, $device, $dir, $name, $storage, $size, $received, $state, $contentType, $sha, $created, $completed, $error, $chunkSize);
            """;
        AddParams(cmd, t);
        await cmd.ExecuteNonQueryAsync(ct);
        return t;
    }

    public Task<TransferInfo?> GetByIdAsync(string id, CancellationToken ct = default) =>
        FindAsync(id, loadChunks: true, ct);

    public Task<TransferInfo?> GetSummaryAsync(string id, CancellationToken ct = default) =>
        FindAsync(id, loadChunks: false, ct);

    private async Task<TransferInfo?> FindAsync(string id, bool loadChunks, CancellationToken ct)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM Transfers WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var transfer = Read(reader);
        if (!loadChunks) return transfer;
        await LoadChunksAsync(connection, transfer, ct);
        RefreshProgress(transfer);
        return transfer;
    }

    public async Task<bool> HasChunkAsync(string id, int chunkIndex, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM TransferChunks WHERE TransferId = $id AND ChunkIndex = $idx;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$idx", chunkIndex);
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    public async Task<long> MarkChunkReceivedAsync(string id, int chunkIndex, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        using var transaction = connection.BeginTransaction();
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO TransferChunks (TransferId, ChunkIndex, ReceivedAt)
            VALUES ($tid, $idx, $ts) ON CONFLICT(TransferId, ChunkIndex) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$tid", id);
        cmd.Parameters.AddWithValue("$idx", chunkIndex);
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var inserted = await cmd.ExecuteNonQueryAsync(ct) == 1;
        // A retry is a no-op. The last chunk can be shorter, even if it arrives first.
        cmd.CommandText = inserted ? """
            UPDATE Transfers
            SET ReceivedBytes = ReceivedBytes + min(ChunkSize, SizeBytes - $idx * ChunkSize),
                State = 'Uploading'
            WHERE Id = $tid AND Direction = 'Upload' AND State IN ('Created','Queued','Uploading','Paused','Interrupted')
                AND $idx >= 0 AND $idx * ChunkSize < SizeBytes
            RETURNING ReceivedBytes;
            """ : "SELECT ReceivedBytes FROM Transfers WHERE Id = $tid;";
        var received = await cmd.ExecuteScalarAsync(ct)
            ?? throw new InvalidOperationException("Передача или номер части недействительны");
        transaction.Commit();
        return (long)received;
    }

    public async Task SetExpectedHashAsync(string id, string sha256, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Transfers SET Sha256 = $sha WHERE Id = $id AND Direction = 'Upload' AND Sha256 IS NULL
            AND State IN ('Created','Queued','Uploading','Paused','Interrupted');
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$sha", sha256);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("Состояние передачи изменилось. Обновите список.");
    }

    public async Task CompleteAsync(string id, string? storageName, string? sha256, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Transfers SET State = $state, StorageName = $storage, Sha256 = $sha,
            CompletedAt = $completed, ReceivedBytes = SizeBytes WHERE Id = $id;
            """;
        cmd.Parameters.AddWithValue("$state", TransferState.Completed.ToString());
        cmd.Parameters.AddWithValue("$storage", (object?)storageName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sha", (object?)sha256 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$completed", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task FailAsync(string id, string errorCode, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE Transfers SET State = $state, ErrorCode = $err, CompletedAt = $now WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$state", TransferState.Failed.ToString());
        cmd.Parameters.AddWithValue("$err", errorCode);
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task CancelAsync(string id, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE Transfers SET State = $state, CompletedAt = $now WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$state", TransferState.Cancelled.ToString());
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<TransferInfo>> GetRecentAsync(int take = 50, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM Transfers ORDER BY CreatedAt DESC LIMIT $take;";
        cmd.Parameters.AddWithValue("$take", take);
        return await ReadSummariesAsync(cmd, ct);
    }

    public async Task<IReadOnlyList<TransferInfo>> GetRecentForDeviceAsync(string deviceId, int take = 100,
        CancellationToken ct = default, TransferDirection? direction = null)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT * FROM Transfers WHERE DeviceId = $device AND ($direction IS NULL OR Direction = $direction)
            ORDER BY State IN ('Completed','Cancelled','Failed'), CreatedAt DESC LIMIT $take;
            """;
        cmd.Parameters.AddWithValue("$device", deviceId);
        cmd.Parameters.AddWithValue("$direction", (object?)direction?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$take", Math.Max(1, take));
        return await ReadSummariesAsync(cmd, ct);
    }

    public async Task<IReadOnlyList<TransferInfo>> GetActiveAsync(CancellationToken ct = default, string? deviceId = null)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM Transfers WHERE State IN ('Created','Queued','Uploading','Downloading','Paused','Interrupted','Verifying')"
            + (deviceId is null ? "" : " AND DeviceId = $device") + " ORDER BY CreatedAt DESC;";
        if (deviceId is not null) cmd.Parameters.AddWithValue("$device", deviceId);
        return await ReadSummariesAsync(cmd, ct);
    }

    public async Task<int> ClearHistoryAsync(string? deviceId = null, TransferDirection? direction = null,
        long? beforeUtcMs = null, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        // TransferChunks are removed by ON DELETE CASCADE. No filesystem operations belong here.
        // Fall back to the start time if a terminal record has no completion timestamp.
        cmd.CommandText = """
            DELETE FROM Transfers
            WHERE State IN ('Completed', 'Cancelled', 'Failed')
              AND ($device IS NULL OR DeviceId = $device)
              AND ($direction IS NULL OR Direction = $direction)
              AND ($before IS NULL OR coalesce(CompletedAt, CreatedAt) < $before);
            """;
        cmd.Parameters.AddWithValue("$device", (object?)deviceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$direction", (object?)direction?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$before", (object?)beforeUtcMs ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<IReadOnlyList<TransferInfo>> ReadSummariesAsync(SqliteCommand cmd, CancellationToken ct)
    {
        var list = new List<TransferInfo>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) list.Add(Read(reader));
        return list;
    }

    private static void RefreshProgress(TransferInfo transfer)
    {
        if (transfer.State is TransferState.Completed or TransferState.Cancelled or TransferState.Failed) return;
        var chunkCount = TransferValidator.ChunkCount(transfer.SizeBytes, transfer.ChunkSize);
        long received = 0;
        foreach (var index in transfer.ReceivedChunks)
        {
            if (index < 0 || index >= chunkCount) continue;
            received += Math.Min(transfer.ChunkSize, transfer.SizeBytes - (long)index * transfer.ChunkSize);
        }
        transfer.ReceivedBytes = received;
    }

    private static async Task LoadChunksAsync(SqliteConnection connection, TransferInfo transfer, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT ChunkIndex FROM TransferChunks WHERE TransferId = $id;";
        cmd.Parameters.AddWithValue("$id", transfer.Id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) transfer.ReceivedChunks.Add(reader.GetInt32(0));
    }

    private static void AddParams(SqliteCommand cmd, TransferInfo t)
    {
        cmd.Parameters.AddWithValue("$id", t.Id);
        cmd.Parameters.AddWithValue("$device", t.DeviceId);
        cmd.Parameters.AddWithValue("$dir", t.Direction.ToString());
        cmd.Parameters.AddWithValue("$name", t.OriginalName);
        cmd.Parameters.AddWithValue("$storage", (object?)t.StorageName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$size", t.SizeBytes);
        cmd.Parameters.AddWithValue("$received", t.ReceivedBytes);
        cmd.Parameters.AddWithValue("$state", t.State.ToString());
        cmd.Parameters.AddWithValue("$contentType", (object?)t.ContentType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sha", (object?)t.Sha256 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", t.CreatedAt);
        cmd.Parameters.AddWithValue("$completed", (object?)t.CompletedAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$error", (object?)t.ErrorCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$chunkSize", t.ChunkSize);
    }

    private static TransferInfo Read(SqliteDataReader r) => new()
    {
        Id = r.GetString(r.GetOrdinal("Id")),
        DeviceId = r.GetString(r.GetOrdinal("DeviceId")),
        Direction = Enum.Parse<TransferDirection>(r.GetString(r.GetOrdinal("Direction"))),
        OriginalName = r.GetString(r.GetOrdinal("OriginalName")),
        StorageName = r.IsDBNull(r.GetOrdinal("StorageName")) ? null : r.GetString(r.GetOrdinal("StorageName")),
        SizeBytes = r.GetInt64(r.GetOrdinal("SizeBytes")),
        ReceivedBytes = r.GetInt64(r.GetOrdinal("ReceivedBytes")),
        State = Enum.Parse<TransferState>(r.GetString(r.GetOrdinal("State"))),
        ContentType = r.IsDBNull(r.GetOrdinal("ContentType")) ? null : r.GetString(r.GetOrdinal("ContentType")),
        Sha256 = r.IsDBNull(r.GetOrdinal("Sha256")) ? null : r.GetString(r.GetOrdinal("Sha256")),
        CreatedAt = r.GetInt64(r.GetOrdinal("CreatedAt")),
        CompletedAt = r.IsDBNull(r.GetOrdinal("CompletedAt")) ? null : r.GetInt64(r.GetOrdinal("CompletedAt")),
        ErrorCode = r.IsDBNull(r.GetOrdinal("ErrorCode")) ? null : r.GetString(r.GetOrdinal("ErrorCode")),
        ChunkSize = r.GetInt32(r.GetOrdinal("ChunkSize"))
    };
}
