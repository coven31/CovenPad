using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using Microsoft.Data.Sqlite;

namespace CovenPad.Infrastructure.Storage;

public sealed class DeviceRepository : IDeviceRepository
{
    private readonly SqliteConnectionFactory _factory;

    public DeviceRepository(SqliteConnectionFactory factory) => _factory = factory;

    public async Task<IReadOnlyList<DeviceInfo>> GetAllAsync(CancellationToken ct = default)
    {
        var list = new List<DeviceInfo>();
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, DisplayName, CreatedAt, LastSeenAt, RevokedAt, PermissionsJson, InstallationId, ClientPlatform, DeletedAt FROM Devices WHERE DeletedAt IS NULL ORDER BY CreatedAt DESC;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) list.Add(Read(reader));
        return list;
    }

    public async Task<DeviceInfo?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, DisplayName, CreatedAt, LastSeenAt, RevokedAt, PermissionsJson, InstallationId, ClientPlatform, DeletedAt FROM Devices WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    public async Task<DeviceInfo> AddAsync(DeviceInfo device, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Devices (Id, DisplayName, CreatedAt, LastSeenAt, RevokedAt, PermissionsJson, InstallationId, ClientPlatform, DeletedAt)
            VALUES ($id, $name, $created, $lastSeen, $revoked, $perms, $installationId, $clientPlatform, $deleted);
            """;
        cmd.Parameters.AddWithValue("$id", device.Id);
        cmd.Parameters.AddWithValue("$name", device.DisplayName);
        cmd.Parameters.AddWithValue("$created", device.CreatedAt.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$lastSeen", (object?)device.LastSeenAt?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$revoked", (object?)device.RevokedAt?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$perms", device.Permissions.ToJson());
        cmd.Parameters.AddWithValue("$installationId", (object?)device.InstallationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$clientPlatform", (object?)device.ClientPlatform ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$deleted", (object?)device.DeletedAt?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
        return device;
    }

    public async Task UpdatePermissionsAsync(string id, DevicePermissions permissions, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE Devices SET PermissionsJson = $perms WHERE Id = $id AND DeletedAt IS NULL;";
        cmd.Parameters.AddWithValue("$perms", permissions.ToJson());
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RenameAsync(string id, string displayName, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE Devices SET DisplayName = $name WHERE Id = $id AND DeletedAt IS NULL;";
        cmd.Parameters.AddWithValue("$name", displayName);
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RevokeAsync(string id, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE Devices SET RevokedAt = $revoked WHERE Id = $id AND DeletedAt IS NULL;";
        cmd.Parameters.AddWithValue("$revoked", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RemoveAsync(string id, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE Devices SET RevokedAt = COALESCE(RevokedAt, $revoked), DeletedAt = $revoked WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$revoked", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task TouchAsync(string id, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE Devices SET LastSeenAt = $ts WHERE Id = $id AND DeletedAt IS NULL;";
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static DeviceInfo Read(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        DisplayName = reader.GetString(1),
        CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
        LastSeenAt = reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
        RevokedAt = reader.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
        Permissions = DevicePermissions.FromJson(reader.IsDBNull(5) ? null : reader.GetString(5)),
        InstallationId = reader.IsDBNull(6) ? null : reader.GetString(6),
        ClientPlatform = reader.IsDBNull(7) ? null : reader.GetString(7),
        DeletedAt = reader.IsDBNull(8) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8))
    };
}
