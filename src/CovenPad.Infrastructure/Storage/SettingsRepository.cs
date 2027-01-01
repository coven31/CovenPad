using System.Text.Json;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using Microsoft.Data.Sqlite;

namespace CovenPad.Infrastructure.Storage;

public sealed class SettingsRepository : ISettingsRepository
{
    private const string BlobKey = "AppSettings";
    private readonly SqliteConnectionFactory _factory;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public SettingsRepository(SqliteConnectionFactory factory) => _factory = factory;

    public async Task<T?> GetAsync<T>(string key, CancellationToken ct = default)
    {
        var json = await GetRawAsync(key, ct);
        if (json is null) return default;
        return JsonSerializer.Deserialize<T>(json, JsonOptions);
    }

    public async Task<string?> GetRawAsync(string key, CancellationToken ct = default)
    {
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Value FROM Settings WHERE Key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result as string;
    }

    public async Task SetAsync<T>(string key, T value, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        await using var connection = await _factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ($key, $value, $updated)
            ON CONFLICT(Key) DO UPDATE SET Value = $value, UpdatedAt = $updated;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", json);
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        var json = await GetRawAsync(BlobKey, ct);
        if (json is not null)
        {
            try { return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings(); }
            catch { /* corrupted blob -> defaults */ }
        }
        return new AppSettings();
    }

    public Task SaveAsync(AppSettings settings, CancellationToken ct = default) =>
        SetAsync(BlobKey, settings, ct);
}
