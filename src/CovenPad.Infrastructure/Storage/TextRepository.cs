using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using Microsoft.Data.Sqlite;

namespace CovenPad.Infrastructure.Storage;

public sealed class TextRepository : ITextRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly ISettingsRepository _settings;

    public TextRepository(SqliteConnectionFactory factory, ISettingsRepository settings)
    {
        _factory = factory;
        _settings = settings;
    }

    public async Task<TextMessage> AppendAsync(TextMessage message, CancellationToken ct = default)
    {
        var settings = await _settings.LoadAsync(ct);
        if (!settings.SaveTextHistory) return message; // history disabled by default
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO TextMessages (Id, DeviceId, Direction, Content, CreatedAt, Pinned)
            VALUES ($id, $device, $dir, $content, $created, $pinned);
            """;
        cmd.Parameters.AddWithValue("$id", message.Id);
        cmd.Parameters.AddWithValue("$device", message.DeviceId);
        cmd.Parameters.AddWithValue("$dir", message.Direction.ToString());
        cmd.Parameters.AddWithValue("$content", message.Content);
        cmd.Parameters.AddWithValue("$created", message.CreatedAt);
        cmd.Parameters.AddWithValue("$pinned", message.Pinned ? 1 : 0);
        await cmd.ExecuteNonQueryAsync(ct);
        await TrimAsync(connection, settings.TextHistoryMaxRecords, ct);
        return message;
    }

    public async Task<TextMessage?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, DeviceId, Direction, Content, CreatedAt, Pinned FROM TextMessages WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new TextMessage
        {
            Id = reader.GetString(0),
            DeviceId = reader.GetString(1),
            Direction = Enum.Parse<TransferDirection>(reader.GetString(2)),
            Content = reader.GetString(3),
            CreatedAt = reader.GetInt64(4),
            Pinned = reader.GetInt32(5) == 1
        };
    }

    public async Task<IReadOnlyList<TextMessage>> GetRecentAsync(int take = 100, CancellationToken ct = default)
    {
        var settings = await _settings.LoadAsync(ct);
        if (!settings.SaveTextHistory) return Array.Empty<TextMessage>();
        var list = new List<TextMessage>();
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, DeviceId, Direction, Content, CreatedAt, Pinned FROM TextMessages ORDER BY CreatedAt DESC LIMIT $take;";
        cmd.Parameters.AddWithValue("$take", take);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new TextMessage
            {
                Id = reader.GetString(0),
                DeviceId = reader.GetString(1),
                Direction = Enum.Parse<TransferDirection>(reader.GetString(2)),
                Content = reader.GetString(3),
                CreatedAt = reader.GetInt64(4),
                Pinned = reader.GetInt32(5) == 1
            });
        }
        return list;
    }

    public async Task<IReadOnlyList<TextMessage>> GetRecentForDeviceAsync(string deviceId, int take = 100, CancellationToken ct = default)
    {
        var settings = await _settings.LoadAsync(ct);
        if (!settings.SaveTextHistory) return Array.Empty<TextMessage>();
        var list = new List<TextMessage>();
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, DeviceId, Direction, Content, CreatedAt, Pinned FROM TextMessages WHERE DeviceId = $device ORDER BY CreatedAt DESC LIMIT $take;";
        cmd.Parameters.AddWithValue("$device", deviceId);
        cmd.Parameters.AddWithValue("$take", Math.Max(1, take));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new TextMessage
            {
                Id = reader.GetString(0),
                DeviceId = reader.GetString(1),
                Direction = Enum.Parse<TransferDirection>(reader.GetString(2)),
                Content = reader.GetString(3),
                CreatedAt = reader.GetInt64(4),
                Pinned = reader.GetInt32(5) == 1
            });
        }
        return list;
    }

    public async Task RemoveAsync(string id, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM TextMessages WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM TextMessages;";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task ClearForDeviceAsync(string deviceId, CancellationToken ct = default, TransferDirection? direction = null)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM TextMessages WHERE DeviceId = $device AND ($direction IS NULL OR Direction = $direction);";
        cmd.Parameters.AddWithValue("$device", deviceId);
        cmd.Parameters.AddWithValue("$direction", (object?)direction?.ToString() ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SetPinnedAsync(string id, bool pinned, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE TextMessages SET Pinned = $p WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$p", pinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task TrimAsync(SqliteConnection connection, int maxRecords, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            DELETE FROM TextMessages WHERE Pinned = 0 AND Id IN (
                SELECT Id FROM TextMessages ORDER BY CreatedAt DESC LIMIT -1 OFFSET $max
            );
            """;
        cmd.Parameters.AddWithValue("$max", maxRecords);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
