using CovenPad.Core.Models;
using CovenPad.Infrastructure.Files;
using CovenPad.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

namespace CovenPad.Infrastructure.Tests;

public sealed class FileTransferServiceTests : IDisposable
{
    private const int ChunkSize = 64 * 1024;
    private readonly TemporaryDatabase _database = new();
    private readonly string _tempRoot;
    private readonly string _receivedRoot;
    private readonly DeviceInfo _device;
    private readonly TransferRepository _transfers;
    private readonly SettingsRepository _settings;
    private readonly SqliteConnectionFactory _factory;
    private readonly FileTransferService _service;

    public FileTransferServiceTests()
    {
        _tempRoot = Path.Combine(_database.Root, "temp");
        _receivedRoot = Path.Combine(_database.Root, "received");
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(_receivedRoot);

        var factory = _factory = _database.Factory;
        DatabaseInitializer.Initialize(factory);
        var settings = _settings = new SettingsRepository(factory);
        var settingsValue = settings.LoadAsync().GetAwaiter().GetResult();
        settingsValue.MaxChunkSizeBytes = ChunkSize;
        settings.SaveAsync(settingsValue).GetAwaiter().GetResult();

        _device = new DeviceInfo { DisplayName = "Test device" };
        _device.Permissions.Grant(DevicePermission.FileSend);
        _device.Permissions.Grant(DevicePermission.FileReceive);
        var devices = new DeviceRepository(factory);
        devices.AddAsync(_device).GetAwaiter().GetResult();
        _transfers = new TransferRepository(factory);
        _service = new FileTransferService(_transfers, devices, settings, _tempRoot, _receivedRoot);
    }

    [Fact]
    public async Task ResumeMatchesTheOriginalFileAndAllAcknowledgedChunksEvenWithGaps()
    {
        var bytes = new byte[ChunkSize * 2 + 19];
        new Random(22).NextBytes(bytes);
        var full = Convert.ToHexString(SHA256.HashData(bytes));
        var transfer = await _service.CreateUploadAsync(_device.Id, "video.bin", bytes.Length, null, full);
        await _service.WriteChunkAsync(transfer.Id, 2, new MemoryStream(bytes[(2 * ChunkSize)..]));
        await _service.WriteChunkAsync(transfer.Id, 0, new MemoryStream(bytes[..ChunkSize]));
        var acknowledged = bytes[..ChunkSize].Concat(bytes[(2 * ChunkSize)..]).ToArray();
        var proof = new ResumeUploadRequest(transfer.OriginalName, bytes.Length, full, 2,
            Convert.ToHexString(SHA256.HashData(acknowledged)));
        var reopened = new FileTransferService(_transfers, new DeviceRepository(_factory), _settings, _tempRoot, _receivedRoot);
        foreach (var other in new[] { proof with { FileName = "other.bin" }, proof with { SizeBytes = 2 },
                     proof with { Sha256 = new string('b', 64) }, proof with { ReceivedSha256 = full } })
            await Assert.ThrowsAsync<InvalidDataException>(() => reopened.ResumeUploadAsync(transfer.Id, other));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.ResumeUploadAsync(transfer.Id, proof with { ReceivedCount = 1 }));
        var resumed = await reopened.ResumeUploadAsync(transfer.Id, proof);
        Assert.Equal([0, 2], resumed.ReceivedChunks.Order());
        await reopened.WriteChunkAsync(transfer.Id, 1, new MemoryStream(bytes[ChunkSize..(ChunkSize * 2)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.CompleteAsync(transfer.Id, new string('d', 64)));
        var done = await reopened.CompleteAsync(transfer.Id, null);
        Assert.Equal(full.ToLowerInvariant(), done.Sha256);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(_receivedRoot, done.StorageName!)));
    }

    [Fact]
    public async Task ResumeRefusesModifiedTemporaryFileAndBindsLegacyHashOnlyAfterValidation()
    {
        var transfer = await _service.CreateUploadAsync(_device.Id, "old.bin", 2, null);
        await _service.WriteChunkAsync(transfer.Id, 0, new MemoryStream([1, 2]));
        var expected = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2 }));
        var proof = new ResumeUploadRequest(transfer.OriginalName, 2, expected, 1, expected);
        var part = Path.Combine(_tempRoot, transfer.Id + ".part");
        await File.WriteAllBytesAsync(part, [3, 4]);
        await Assert.ThrowsAsync<InvalidDataException>(() => _service.ResumeUploadAsync(transfer.Id, proof));
        Assert.Null((await _transfers.GetSummaryAsync(transfer.Id))!.Sha256);
        await File.WriteAllBytesAsync(part, [1, 2]);
        await _service.ResumeUploadAsync(transfer.Id, proof);
        Assert.Equal(expected.ToLowerInvariant(), (await _transfers.GetSummaryAsync(transfer.Id))!.Sha256);
        await File.WriteAllBytesAsync(part, [3, 4]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteAsync(transfer.Id, null));
        Assert.False(File.Exists(Path.Combine(_receivedRoot, transfer.OriginalName)));
    }

    [Fact]
    public async Task CancellationDuringPublicationReportsProgressAndRemovesOnlyTheStagingCopy()
    {
        var path = Path.Combine(_tempRoot, "publish.bin");
        await File.WriteAllBytesAsync(path, new byte[ChunkSize * 3]);
        using var cts = new CancellationTokenSource();
        var received = new List<long>();
        var progress = new CallbackProgress(value => { received.Add(value); cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.CreateDownloadAsync(_device.Id, path, progress, cts.Token));
        Assert.NotEmpty(received);
        Assert.True(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_receivedRoot));
        Assert.Empty(await _transfers.GetRecentAsync());
    }

    private sealed class CallbackProgress(Action<long> action) : IProgress<long>
    {
        public void Report(long value) => action(value);
    }

    [Fact]
    public async Task ParallelUploads_ReportFirstProgressIndependently()
    {
        var a = await _service.CreateUploadAsync(_device.Id, "first.bin", ChunkSize * 2, null);
        var b = await _service.CreateUploadAsync(_device.Id, "second.bin", ChunkSize * 2, null);
        var events = new List<string>();
        _service.TransferChanged += transfer => events.Add(transfer.Id);
        await _service.WriteChunkAsync(a.Id, 0, new MemoryStream(new byte[ChunkSize]));
        await _service.WriteChunkAsync(b.Id, 0, new MemoryStream(new byte[ChunkSize]));
        Assert.Equal([a.Id, b.Id], events);
        await _service.CancelAsync(a.Id);
        await _service.CancelAsync(b.Id);
    }

    [Fact]
    public async Task LastChunk_UsesActualBytes_AndCompleteAlwaysComputesHash()
    {
        var transfer = await _service.CreateUploadAsync(_device.Id, "last.bin", ChunkSize + 10, null);

        // Write the short last chunk first: progress must be 10 bytes, not one full chunk.
        await _service.WriteChunkAsync(transfer.Id, 1, new MemoryStream(new byte[10]));
        var afterLast = await _service.GetAsync(transfer.Id);
        Assert.Equal(10, afterLast!.ReceivedBytes);

        await _service.WriteChunkAsync(transfer.Id, 0, new MemoryStream(new byte[ChunkSize]));
        var completed = await _service.CompleteAsync(transfer.Id, null);

        Assert.Equal(TransferState.Completed, completed.State);
        Assert.Equal(ChunkSize + 10, completed.ReceivedBytes);
        Assert.False(string.IsNullOrWhiteSpace(completed.Sha256));
        Assert.True(File.Exists(Path.Combine(_receivedRoot, completed.StorageName!)));
    }

    [Fact]
    public async Task Complete_RejectsTruncatedFile()
    {
        var transfer = await _service.CreateUploadAsync(_device.Id, "truncated.bin", ChunkSize + 10, null);
        await _service.WriteChunkAsync(transfer.Id, 0, new MemoryStream(new byte[ChunkSize]));
        await _service.WriteChunkAsync(transfer.Id, 1, new MemoryStream(new byte[10]));
        var partPath = Path.Combine(_tempRoot, transfer.Id + ".part");
        using (var stream = File.OpenWrite(partPath)) stream.SetLength(5);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteAsync(transfer.Id, null));
        var failed = await _transfers.GetByIdAsync(transfer.Id);
        Assert.Equal(TransferState.Failed, failed!.State);
        Assert.Equal("SIZE_MISMATCH", failed.ErrorCode);
        Assert.False(File.Exists(partPath));
    }

    [Fact]
    public async Task InvalidHash_CannotBeBypassedByCompletingAgain()
    {
        var transfer = await _service.CreateUploadAsync(_device.Id, "wrong.bin", 1, null);
        await _service.WriteChunkAsync(transfer.Id, 0, new MemoryStream([1]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteAsync(transfer.Id, "wrong"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteAsync(transfer.Id, null));
        Assert.Equal("SHA256_MISMATCH", (await _service.GetAsync(transfer.Id))!.ErrorCode);
        Assert.Empty(Directory.GetFiles(_tempRoot));
        Assert.Empty(Directory.GetFiles(_receivedRoot));
    }

    [Fact]
    public async Task ConcurrentChunks_AreSerialized_AndCompletionIsIdempotent()
    {
        var transfer = await _service.CreateUploadAsync(_device.Id, "parallel.bin", ChunkSize * 2L, null);
        await Task.WhenAll(
            _service.WriteChunkAsync(transfer.Id, 0, new MemoryStream(new byte[ChunkSize])),
            _service.WriteChunkAsync(transfer.Id, 1, new MemoryStream(new byte[ChunkSize])));

        var current = await _service.GetAsync(transfer.Id);
        Assert.Equal(ChunkSize * 2L, current!.ReceivedBytes);
        Assert.Equal(2, current.ReceivedChunks.Count);

        var completed = await _service.CompleteAsync(transfer.Id, null);
        var repeated = await _service.CompleteAsync(transfer.Id, completed.Sha256);
        Assert.Equal(TransferState.Completed, repeated.State);
        Assert.Equal(completed.StorageName, repeated.StorageName);
    }

    [Fact]
    public async Task Cancel_CompletedTransfer_DoesNotHideReceivedFile()
    {
        var transfer = await _service.CreateUploadAsync(_device.Id, "finished.bin", ChunkSize, null);
        await _service.WriteChunkAsync(transfer.Id, 0, new MemoryStream(new byte[ChunkSize]));
        var completed = await _service.CompleteAsync(transfer.Id, null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CancelAsync(transfer.Id));
        var current = await _service.GetAsync(transfer.Id);
        Assert.Equal(TransferState.Completed, current!.State);
        Assert.True(File.Exists(Path.Combine(_receivedRoot, completed.StorageName!)));
    }

    [Fact]
    public async Task GetAsync_RecalculatesProgressFromRecordedChunks()
    {
        var transfer = await _service.CreateUploadAsync(_device.Id, "progress.bin", ChunkSize * 2L, null);
        await _transfers.MarkChunkReceivedAsync(transfer.Id, 1);

        var current = await _service.GetAsync(transfer.Id);
        Assert.Equal(ChunkSize, current!.ReceivedBytes);
    }

    [Fact]
    public async Task CreateDownload_PublishesCompletedFileForTargetDevice()
    {
        var sourcePath = Path.Combine(_database.Root, "source.txt");
        await File.WriteAllTextAsync(sourcePath, "owner-selected content");
        TransferInfo? notified = null;
        _service.TransferChanged += transfer => notified = transfer;

        var transfer = await _service.CreateDownloadAsync(_device.Id, sourcePath);

        Assert.Equal(TransferDirection.Download, transfer.Direction);
        Assert.Equal(TransferState.Completed, transfer.State);
        Assert.Equal(_device.Id, transfer.DeviceId);
        Assert.Equal(transfer.Id, notified!.Id);
        await using var stream = await _service.OpenDownloadAsync(transfer.Id);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        Assert.Equal("owner-selected content", await reader.ReadToEndAsync());
    }

    private sealed class NetworkStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public int LargestRead { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            LargestRead = Math.Max(LargestRead, buffer.Length);
            return base.ReadAsync(buffer, ct);
        }
    }

    [Fact]
    public async Task Streaming_RejectsShortAndOversizedChunks_AndProtectsConfirmedBytes()
    {
        var settings = await _settings.LoadAsync();
        settings.MaxChunkSizeBytes = 4 * ChunkSize;
        await _settings.SaveAsync(settings);
        var data = new byte[settings.MaxChunkSizeBytes];
        Random.Shared.NextBytes(data);
        var t = await _service.CreateUploadAsync(_device.Id, "stream.bin", data.Length + 1, null);
        await _service.WriteChunkAsync(t.Id, 1, new NetworkStream([42]));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.WriteChunkAsync(t.Id, 0, new NetworkStream(data[..^1])));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.WriteChunkAsync(t.Id, 0, new NetworkStream([.. data, 1, 2, 3])));
        Assert.Equal(1, (await _transfers.GetSummaryAsync(t.Id))!.ReceivedBytes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteAsync(t.Id, null));
        var stream = new NetworkStream(data);
        var progress = await _service.WriteChunkAsync(t.Id, 0, stream);
        Assert.InRange(stream.LargestRead, 1, ChunkSize);
        Assert.Equal(data.Length + 1, progress.ReceivedBytes);
        var retry = await _service.WriteChunkAsync(t.Id, 0, new NetworkStream(data));
        Assert.Equal(progress.ReceivedBytes, retry.ReceivedBytes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.WriteChunkAsync(t.Id, 1, new NetworkStream([13])));
        var completed = await _service.CompleteAsync(t.Id, null);
        var saved = await File.ReadAllBytesAsync(Path.Combine(_receivedRoot, completed.StorageName!));
        Assert.Equal<byte>([.. data, 42], saved);
        Assert.Null(await _service.OpenDownloadAsync(t.Id));
    }

    [Fact]
    public async Task FailedAllocation_DoesNotOccupyAnUploadSlot()
    {
        Directory.Delete(_tempRoot);
        await Assert.ThrowsAnyAsync<IOException>(() => _service.CreateUploadAsync(_device.Id, "a.bin", 50, null));
        Assert.Empty(await _transfers.GetActiveAsync());
    }

    [Fact]
    public async Task DatabaseFailure_RestoresPartAndAllowsRetryWithoutOverwritingAnotherFile()
    {
        var t = await _service.CreateUploadAsync(_device.Id, "report.txt", 1, null);
        await _service.WriteChunkAsync(t.Id, 0, new MemoryStream([1]));
        var existing = Path.Combine(_receivedRoot, t.OriginalName);
        await File.WriteAllTextAsync(existing, "original");
        using var connection = _factory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "CREATE TRIGGER FailCommit BEFORE UPDATE ON Transfers BEGIN SELECT RAISE(ABORT, 'test'); END;";
        cmd.ExecuteNonQuery();
        await Assert.ThrowsAsync<SqliteException>(() => _service.CompleteAsync(t.Id, null));
        Assert.True(File.Exists(Path.Combine(_tempRoot, t.Id + ".part")));
        Assert.Single(Directory.GetFiles(_receivedRoot));
        cmd.CommandText = "DROP TRIGGER FailCommit;";
        cmd.ExecuteNonQuery();
        var retry = await _service.CompleteAsync(t.Id, null);
        Assert.Equal("report_1.txt", retry.StorageName);
        Assert.Equal("original", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task HistoryClear_RemovesOnlyTerminalRowsAndChunks_KeepsFilesAndActiveTransfers()
    {
        var completed = await _service.CreateUploadAsync(_device.Id, "done.bin", 1, null);
        await _service.WriteChunkAsync(completed.Id, 0, new MemoryStream([8]));
        completed = await _service.CompleteAsync(completed.Id, null);
        var active = await _service.CreateUploadAsync(_device.Id, "active.bin", 2, null);
        var cancelled = await _service.CreateUploadAsync(_device.Id, "cancel.bin", 0, null);
        await _service.CancelAsync(cancelled.Id);
        var source = Path.Combine(_receivedRoot, completed.StorageName!);
        var download = await _service.CreateDownloadAsync(_device.Id, source);
        var events = new List<string?>();
        _service.HistoryCleared += events.Add;
        Assert.Equal(0, await _service.ClearHistoryAsync("another-device"));
        Assert.Equal(2, await _service.ClearHistoryAsync(_device.Id, TransferDirection.Upload));
        Assert.Equal(_device.Id, Assert.Single(events));
        Assert.NotNull(await _transfers.GetByIdAsync(download.Id));
        Assert.Null(await _transfers.GetByIdAsync(completed.Id));
        Assert.False(await _transfers.HasChunkAsync(completed.Id, 0));
        Assert.Equal(1, await _service.ClearHistoryAsync());
        Assert.Null(events.Last());
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(Path.Combine(_receivedRoot, download.StorageName!)));
        Assert.Equal(active.Id, Assert.Single(await _transfers.GetRecentAsync()).Id);
        await _service.WriteChunkAsync(active.Id, 0, new MemoryStream([3, 5]));
        Assert.Equal(TransferState.Completed, (await _service.CompleteAsync(active.Id, null)).State);
    }

    [Fact]
    public async Task AutoCleanup_DefaultsOff_UsesCompletionTimeAndPreservesInterruptedTransfers()
    {
        var old = DateTimeOffset.UtcNow.AddDays(-40).ToUnixTimeMilliseconds();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var recent = new TransferInfo { DeviceId = _device.Id, CreatedAt = old, CompletedAt = now, State = TransferState.Completed };
        var interrupted = new TransferInfo { DeviceId = _device.Id, CreatedAt = old, State = TransferState.Interrupted };
        await _transfers.CreateAsync(recent);
        await _transfers.CreateAsync(interrupted);
        foreach (var state in new[] { TransferState.Completed, TransferState.Cancelled, TransferState.Failed })
            await _transfers.CreateAsync(new TransferInfo { DeviceId = _device.Id, CreatedAt = old, State = state });
        Assert.Equal(0, await _service.ClearExpiredHistoryAsync());
        var settings = await _settings.LoadAsync();
        settings.TransferHistoryRetentionDays = 30;
        await _settings.SaveAsync(settings);
        Assert.Equal(3, await _service.ClearExpiredHistoryAsync());
        Assert.Equal(0, await _service.ClearExpiredHistoryAsync());
        Assert.NotNull(await _service.GetAsync(recent.Id));
        Assert.NotNull(await _service.GetAsync(interrupted.Id));
    }

    [Fact]
    public async Task Complete_StagesAndVerifiesAcrossTempAndApplicationVolumes()
    {
        var target = Path.Combine(AppContext.BaseDirectory, $"receive-{Guid.NewGuid():N}");
        try
        {
            var service = new FileTransferService(_transfers, new DeviceRepository(_factory), _settings, _tempRoot, target);
            byte[] data = [1, 2, 3, 4];
            var t = await service.CreateUploadAsync(_device.Id, "cross.bin", data.Length, null);
            await service.WriteChunkAsync(t.Id, 0, new NetworkStream(data));
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
            var result = await service.CompleteAsync(t.Id, hash);
            Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(target, result.StorageName!)));
            Assert.Single(Directory.GetFiles(target));
            Assert.Empty(Directory.GetFiles(_tempRoot));
        }
        finally { if (Directory.Exists(target)) Directory.Delete(target, true); }
    }

    [Fact]
    public async Task EmptyUpload_ReportsFullProgressOnlyOnceCompleted()
    {
        var transfer = await _service.CreateUploadAsync(_device.Id, "empty.txt", 0, null);
        Assert.Equal(0, transfer.ProgressPercent);
        Assert.Equal(100, (await _service.CompleteAsync(transfer.Id, null)).ProgressPercent);
    }

    public void Dispose() => _database.Dispose();
}
