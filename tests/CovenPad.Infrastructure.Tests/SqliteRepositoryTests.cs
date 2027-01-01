using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Infrastructure.Storage;

namespace CovenPad.Infrastructure.Tests;

public class SqliteRepositoryTests : IDisposable
{
    private readonly TemporaryDatabase _database = new();
    private SqliteConnectionFactory Factory => _database.Factory;
    private readonly SettingsRepository _settings;
    private readonly DeviceRepository _devices;
    private readonly TransferRepository _transfers;
    private readonly TextRepository _texts;

    public SqliteRepositoryTests()
    {
        DatabaseInitializer.Initialize(Factory);
        _settings = new SettingsRepository(Factory);
        _devices = new DeviceRepository(Factory);
        _transfers = new TransferRepository(Factory);
        _texts = new TextRepository(Factory, _settings);
    }

    [Fact]
    public void Initialize_CreatesSchema()
    {
        using var conn = Factory.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('Settings','Devices','Transfers','TextMessages','TimerState');";
        Assert.Equal(5, Convert.ToInt32(cmd.ExecuteScalar()));
    }

    [Fact]
    public async Task Settings_RoundTrip()
    {
        var s = new AppSettings { ComputerName = "Тестовый ПК", Port = 12345, SaveTextHistory = true };
        await _settings.SaveAsync(s);
        var loaded = await _settings.LoadAsync();
        Assert.Equal("Тестовый ПК", loaded.ComputerName);
        Assert.Equal(12345, loaded.Port);
        Assert.True(loaded.SaveTextHistory);
    }

    [Fact]
    public async Task Settings_PreservesUnicode()
    {
        var s = new AppSettings { ComputerName = "Компьютер 😀 кириллица" };
        await _settings.SaveAsync(s);
        var loaded = await _settings.LoadAsync();
        Assert.Equal("Компьютер 😀 кириллица", loaded.ComputerName);
    }

    [Fact]
    public async Task Device_AddGetUpdateRevoke()
    {
        var device = new DeviceInfo
        {
            DisplayName = "Мой iPhone",
            InstallationId = "0123456789abcdef0123456789abcdef",
            ClientPlatform = "iPhone · Safari"
        };
        device.Permissions.Grant(DevicePermission.MediaRead);
        await _devices.AddAsync(device);

        var loaded = await _devices.GetByIdAsync(device.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Мой iPhone", loaded!.DisplayName);
        Assert.Equal(device.InstallationId, loaded.InstallationId);
        Assert.Equal("iPhone · Safari", loaded.ClientPlatform);
        Assert.Equal("01234567", loaded.InstallationShortId);
        Assert.True(loaded.Permissions.Has(DevicePermission.MediaRead));
        Assert.True(loaded.IsTrusted);

        var perms = new DevicePermissions();
        perms.Grant(DevicePermission.AudioControl);
        await _devices.UpdatePermissionsAsync(device.Id, perms);
        loaded = await _devices.GetByIdAsync(device.Id);
        Assert.True(loaded!.Permissions.Has(DevicePermission.AudioControl));
        Assert.False(loaded.Permissions.Has(DevicePermission.MediaRead));

        await _devices.RenameAsync(device.Id, "iPhone Coven");
        loaded = await _devices.GetByIdAsync(device.Id);
        Assert.Equal("iPhone Coven", loaded!.DisplayName);

        await _devices.RevokeAsync(device.Id);
        loaded = await _devices.GetByIdAsync(device.Id);
        Assert.False(loaded!.IsTrusted);
        Assert.NotNull(loaded.RevokedAt);
    }

    [Fact]
    public async Task Device_SoftDelete_PreservesTransferHistory()
    {
        var device = new DeviceInfo { DisplayName = "Test iPhone" };
        await _devices.AddAsync(device);
        var transfer = new TransferInfo
        {
            DeviceId = device.Id,
            Direction = TransferDirection.Upload,
            OriginalName = "keep.bin",
            SizeBytes = 10,
            ChunkSize = 10
        };
        await _transfers.CreateAsync(transfer);

        await _devices.RemoveAsync(device.Id);

        Assert.Empty(await _devices.GetAllAsync());
        var deleted = await _devices.GetByIdAsync(device.Id);
        Assert.NotNull(deleted);
        Assert.False(deleted!.IsTrusted);
        Assert.NotNull(deleted.DeletedAt);
        Assert.NotNull(await _transfers.GetByIdAsync(transfer.Id));
    }

    [Fact]
    public async Task Transfer_CreateProgressComplete()
    {
        var device = new DeviceInfo { DisplayName = "Dev" };
        await _devices.AddAsync(device);

        var transfer = new TransferInfo
        {
            DeviceId = device.Id,
            Direction = TransferDirection.Upload,
            OriginalName = "file.bin",
            SizeBytes = 1000,
            ChunkSize = 100
        };
        await _transfers.CreateAsync(transfer);

        Assert.Equal(100, await _transfers.MarkChunkReceivedAsync(transfer.Id, 0));
        Assert.Equal(100, await _transfers.MarkChunkReceivedAsync(transfer.Id, 0));
        var summary = await _transfers.GetSummaryAsync(transfer.Id);
        Assert.Equal(100, summary!.ReceivedBytes);
        Assert.Equal(TransferState.Uploading, summary.State);
        Assert.Empty(summary.ReceivedChunks);
        var loaded = await _transfers.GetByIdAsync(transfer.Id);
        Assert.Equal(100, loaded!.ReceivedBytes);
        Assert.Contains(0, loaded.ReceivedChunks);

        await _transfers.CompleteAsync(transfer.Id, "stored.bin", "abc123");
        loaded = await _transfers.GetByIdAsync(transfer.Id);
        Assert.Equal(TransferState.Completed, loaded!.State);
        Assert.Equal("stored.bin", loaded.StorageName);
        Assert.Equal("abc123", loaded.Sha256);
        Assert.NotNull(loaded.CompletedAt);
    }

    [Fact]
    public async Task Startup_ReconcilesLegacyPartialUploadBeforeListingAndResuming()
    {
        var device = await _devices.AddAsync(new DeviceInfo { DisplayName = "Phone" });
        var upload = await _transfers.CreateAsync(new TransferInfo
        {
            DeviceId = device.Id, SizeBytes = 215, ChunkSize = 100, CreatedAt = 1
        });
        await _transfers.MarkChunkReceivedAsync(upload.Id, 2);
        var done = await _transfers.CreateAsync(new TransferInfo
        {
            DeviceId = device.Id, SizeBytes = 7, ReceivedBytes = 7, State = TransferState.Completed
        });
        using (var connection = Factory.CreateConnection())
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE Transfers SET ReceivedBytes = 215 WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", upload.Id);
            cmd.ExecuteNonQuery();
        }
        Assert.Equal(1, await TransferRepository.ReconcileUploadsAsync(Factory));
        Assert.Equal(0, await TransferRepository.ReconcileUploadsAsync(Factory));
        Assert.Equal(15, (await _transfers.GetSummaryAsync(upload.Id))!.ReceivedBytes);
        Assert.Equal(15, Assert.Single(await _transfers.GetRecentForDeviceAsync(device.Id, 1)).ReceivedBytes);
        Assert.Equal(115, await _transfers.MarkChunkReceivedAsync(upload.Id, 0));
        Assert.Equal(7, (await _transfers.GetSummaryAsync(done.Id))!.ReceivedBytes);
    }

    [Fact]
    public async Task Transfer_GetRecent_Pagination()
    {
        var device = new DeviceInfo { DisplayName = "Dev" };
        await _devices.AddAsync(device);
        for (var i = 0; i < 5; i++)
        {
            await _transfers.CreateAsync(new TransferInfo
            {
                DeviceId = device.Id, Direction = TransferDirection.Upload,
                OriginalName = $"f{i}.bin", SizeBytes = 10
            });
        }
        var recent = await _transfers.GetRecentAsync(3);
        Assert.Equal(3, recent.Count);
        var all = await _transfers.GetRecentAsync(10);
        Assert.Equal(5, all.Count);
    }

    [Fact]
    public async Task Text_HistoryDisabledByDefault()
    {
        // SaveTextHistory defaults to false
        var settings = await _settings.LoadAsync();
        Assert.False(settings.SaveTextHistory);
        var msg = new TextMessage { DeviceId = "d", Direction = TransferDirection.Upload, Content = "hello" };
        await _texts.AppendAsync(msg);
        var recent = await _texts.GetRecentAsync();
        Assert.Empty(recent); // history disabled -> not stored
    }

    [Fact]
    public async Task Text_HistoryEnabled_StoresAndClears()
    {
        var s = await _settings.LoadAsync();
        s.SaveTextHistory = true;
        await _settings.SaveAsync(s);

        var msg = new TextMessage { DeviceId = "d", Direction = TransferDirection.Upload, Content = "Привет 👋" };
        await _texts.AppendAsync(msg);
        var recent = await _texts.GetRecentAsync();
        Assert.Single(recent);
        Assert.Equal("Привет 👋", recent[0].Content);

        await _texts.ClearAsync();
        Assert.Empty(await _texts.GetRecentAsync());
    }

    [Fact]
    public async Task Migration_Reapply_NoDataLoss()
    {
        var s = new AppSettings { ComputerName = "KeepMe" };
        await _settings.SaveAsync(s);
        // Re-initialize (simulate second run of migrations)
        DatabaseInitializer.Initialize(Factory);
        var loaded = await _settings.LoadAsync();
        Assert.Equal("KeepMe", loaded.ComputerName);
    }

    public void Dispose() => _database.Dispose();
}
