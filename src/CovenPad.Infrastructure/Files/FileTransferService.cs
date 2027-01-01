using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Validation;

namespace CovenPad.Infrastructure.Files;

public sealed class FileTransferService : IFileTransferService
{
    private readonly ITransferRepository _transfers;
    private readonly IDeviceRepository _devices;
    private readonly ISettingsRepository _settings;
    private readonly string _tempRoot;
    private readonly string _receivedRoot;
    private const int BufferSize = 64 * 1024;
    private readonly Dictionary<string, TransferGate> _transferLocks = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _createLock = new(1, 1);
    private readonly object _finalizeLock = new();
    private readonly ConcurrentDictionary<string, long> _lastProgressNotification = new(StringComparer.Ordinal);

    public event Action<TransferInfo>? TransferChanged;
    public event Action<string?>? HistoryCleared;

    public FileTransferService(ITransferRepository transfers, IDeviceRepository devices, ISettingsRepository settings, string tempRoot, string receivedRoot)
    {
        _transfers = transfers;
        _devices = devices;
        _settings = settings;
        _tempRoot = tempRoot;
        _receivedRoot = receivedRoot;
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(_receivedRoot);
    }

    public async Task<TransferInfo> CreateUploadAsync(string deviceId, string fileName, long sizeBytes, string? contentType,
        string? expectedSha256 = null, CancellationToken ct = default)
    {
        var device = await _devices.GetByIdAsync(deviceId, ct);
        if (device is null || !device.IsTrusted) throw new UnauthorizedAccessException("Устройство не доверено");
        if (!device.Permissions.Has(DevicePermission.FileSend)) throw new UnauthorizedAccessException("Нет разрешения FileSend");

        var settings = await _settings.LoadAsync(ct);
        var (ok, error) = TransferValidator.ValidateNewFile(fileName, sizeBytes, settings.MaxChunkSizeBytes);
        if (!ok) throw new ArgumentException(error);
        if (expectedSha256 != null && !TransferValidator.IsSha256(expectedSha256))
            throw new ArgumentException("Неверная контрольная сумма SHA-256");

        await _createLock.WaitAsync(ct);
        try
        {
            if (settings.MaxConcurrentTransfersPerDevice > 0 &&
                (await _transfers.GetActiveAsync(ct, deviceId)).Count >= settings.MaxConcurrentTransfersPerDevice)
                throw new TransferLimitException(settings.MaxConcurrentTransfersPerDevice);

            var transfer = new TransferInfo
            {
                DeviceId = deviceId,
                Direction = TransferDirection.Upload,
                OriginalName = FileNameValidator.Normalize(fileName),
                SizeBytes = sizeBytes,
                ContentType = contentType,
                State = TransferState.Created,
                Sha256 = expectedSha256?.ToLowerInvariant(),
                ChunkSize = settings.MaxChunkSizeBytes
            };
            var tempFile = Path.Combine(_tempRoot, transfer.Id + ".part");
            var created = false;
            try
            {
                using (var fs = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    fs.SetLength(sizeBytes);
                }
                await _transfers.CreateAsync(transfer, ct);
            }
            catch
            {
                if (created) TryDelete(tempFile);
                throw;
            }
            Notify(transfer);
            return transfer;
        }
        finally
        {
            _createLock.Release();
        }
    }

    public async Task<TransferInfo> ResumeUploadAsync(string transferId, ResumeUploadRequest request, CancellationToken ct = default)
    {
        if (!TransferValidator.IsSha256(request.Sha256) || !TransferValidator.IsSha256(request.ReceivedSha256) ||
            request.ReceivedCount < 0 || string.IsNullOrWhiteSpace(request.FileName))
            throw new ArgumentException("Неверные данные для продолжения передачи");

        var gate = await EnterAsync(transferId, ct);
        try
        {
            var transfer = await _transfers.GetByIdAsync(transferId, ct)
                ?? throw new KeyNotFoundException("Передача не найдена");
            if (transfer.Direction != TransferDirection.Upload || transfer.State is not
                (TransferState.Created or TransferState.Queued or TransferState.Uploading or TransferState.Paused or TransferState.Interrupted))
                throw new InvalidOperationException("Передача уже завершена");
            if (request.SizeBytes != transfer.SizeBytes || FileNameValidator.Normalize(request.FileName) != transfer.OriginalName ||
                (transfer.Sha256 != null && !transfer.Sha256.Equals(request.Sha256, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Выберите тот же файл, с которого началась передача");
            if (transfer.ReceivedChunks.Count != request.ReceivedCount)
                throw new InvalidOperationException("Список принятых частей изменился. Повторите попытку.");

            var path = Path.Combine(_tempRoot, transfer.Id + ".part");
            await using var file = OpenSequentialRead(path);
            if (file.Length != transfer.SizeBytes)
                throw new InvalidDataException("Размер временного файла изменился");
            var hash = await HashReceivedAsync(file, transfer, ct);
            if (!hash.Equals(request.ReceivedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Уже полученные части не совпадают с выбранным файлом");

            // If the original hash is missing, bind it only after checking all existing bytes.
            if (transfer.Sha256 is null)
            {
                transfer.Sha256 = request.Sha256.ToLowerInvariant();
                await _transfers.SetExpectedHashAsync(transfer.Id, transfer.Sha256, ct);
            }
            return transfer;
        }
        finally { Leave(transferId, gate); }
    }

    private static async Task<string> HashReceivedAsync(FileStream file, TransferInfo transfer, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            // Concatenate only acknowledged chunks, in file order. Out-of-order uploads can have holes.
            foreach (var index in transfer.ReceivedChunks.Order())
            {
                var start = (long)index * transfer.ChunkSize;
                if (start < 0 || start >= file.Length) throw new InvalidDataException("Недопустимый номер части файла");
                if (file.Position != start) file.Position = start;
                var remaining = Math.Min(transfer.ChunkSize, file.Length - start);
                while (remaining > 0)
                {
                    var count = (int)Math.Min(remaining, BufferSize);
                    await file.ReadExactlyAsync(buffer.AsMemory(0, count), ct);
                    hash.AppendData(buffer, 0, count);
                    remaining -= count;
                }
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    public async Task<TransferInfo> CreateDownloadAsync(string deviceId, string filePath,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var device = await _devices.GetByIdAsync(deviceId, ct);
        if (device is null || !device.IsTrusted) throw new UnauthorizedAccessException("Устройство не доверено");
        if (!device.Permissions.Has(DevicePermission.FileReceive)) throw new UnauthorizedAccessException("Нет разрешения FileReceive");
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new ArgumentException("Файл не найден");

        var source = new FileInfo(filePath);
        if (source.Length > TransferValidator.MaxFileSizeBytes)
            throw new ArgumentException("Файл слишком большой");
        var settings = await _settings.LoadAsync(ct);
        var transfer = new TransferInfo
        {
            DeviceId = deviceId,
            Direction = TransferDirection.Download,
            OriginalName = FileNameValidator.Normalize(source.Name),
            SizeBytes = source.Length,
            ReceivedBytes = source.Length,
            ContentType = "application/octet-stream",
            State = TransferState.Completed,
            ChunkSize = settings.MaxChunkSizeBytes
        };
        // Stage on the destination volume so publication is a rename, even for an external source.
        var staging = Path.Combine(_receivedRoot, transfer.Id + ".part");
        await using (var input = OpenSequentialRead(filePath))
            transfer.Sha256 = await CopyAndHashAsync(input, staging, transfer.SizeBytes, ct, progress);
        var ownedPath = staging;
        try
        {
            var recipient = await _devices.GetByIdAsync(deviceId, ct);
            if (recipient is null || !recipient.IsTrusted || !recipient.Permissions.Has(DevicePermission.FileReceive))
                throw new UnauthorizedAccessException("Доступ к получению файлов отозван");
            ct.ThrowIfCancellationRequested();
            ownedPath = PublishFile(staging, transfer);
            await _transfers.CreateAsync(transfer, CancellationToken.None);
        }
        catch
        {
            TryDelete(ownedPath);
            throw;
        }
        Notify(transfer);
        return transfer;
    }

    public async Task<TransferInfo> WriteChunkAsync(string transferId, int chunkIndex, Stream data, CancellationToken ct = default)
    {
        var gate = await EnterAsync(transferId, ct);
        try
        {
            var transfer = await _transfers.GetSummaryAsync(transferId, ct)
                ?? throw new KeyNotFoundException("Передача не найдена");
            if (transfer.Direction != TransferDirection.Upload ||
                transfer.State is TransferState.Completed or TransferState.Cancelled or TransferState.Failed or TransferState.Verifying)
                throw new InvalidOperationException("Передача завершена");

            var chunkCount = TransferValidator.ChunkCount(transfer.SizeBytes, transfer.ChunkSize);
            if (chunkIndex < 0 || chunkIndex >= chunkCount) throw new ArgumentOutOfRangeException(nameof(chunkIndex));

            var offset = (long)chunkIndex * transfer.ChunkSize;
            var expectedSize = (int)Math.Min(transfer.ChunkSize, transfer.SizeBytes - offset);
            if (data.CanSeek && data.Length - data.Position != expectedSize)
                throw new ArgumentException($"Ожидалась часть размером {expectedSize} байт");

            var duplicate = await _transfers.HasChunkAsync(transfer.Id, chunkIndex, ct);
            var tempFile = Path.Combine(_tempRoot, transfer.Id + ".part");
            await using (var file = new FileStream(tempFile, FileMode.Open, duplicate ? FileAccess.Read : FileAccess.Write,
                FileShare.Read, bufferSize: 1, FileOptions.Asynchronous))
            {
                file.Position = offset;
                await ReceiveChunkAsync(data, file, expectedSize, duplicate, ct);
            }
            if (!duplicate)
            {
                transfer.ReceivedBytes = await _transfers.MarkChunkReceivedAsync(transfer.Id, chunkIndex, ct);
                transfer.State = TransferState.Uploading;
                var now = Environment.TickCount64;
                // This transfer's gate serializes writes; other uploads have independent clocks.
                if (transfer.ReceivedBytes == transfer.SizeBytes ||
                    !_lastProgressNotification.TryGetValue(transferId, out var previous) || now - previous >= 500)
                {
                    _lastProgressNotification[transferId] = now;
                    Notify(transfer);
                }
            }
            return transfer;
        }
        finally
        {
            Leave(transferId, gate);
        }
    }

    private static async Task ReceiveChunkAsync(Stream data, FileStream file, int expectedSize, bool duplicate, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        var existing = duplicate ? ArrayPool<byte>.Shared.Rent(BufferSize) : null;
        try
        {
            var remaining = expectedSize;
            while (remaining > 0)
            {
                var part = buffer.AsMemory(0, Math.Min(remaining, BufferSize));
                var count = await data.ReadAtLeastAsync(part, part.Length, throwOnEndOfStream: false, ct);
                if (count != part.Length) throw new ArgumentException("Получена неполная часть файла");
                if (existing is null)
                    await file.WriteAsync(part[..count], ct);
                else
                {
                    // A retry must never overwrite bytes already acknowledged to the client.
                    await file.ReadExactlyAsync(existing.AsMemory(0, count), ct);
                    if (!part.Span[..count].SequenceEqual(existing.AsSpan(0, count)))
                        throw new InvalidOperationException("Содержимое уже принятой части отличается");
                }
                remaining -= count;
            }
            if (await data.ReadAsync(buffer.AsMemory(0, 1), ct) != 0)
                throw new ArgumentException("Превышен размер части файла");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (existing is not null) ArrayPool<byte>.Shared.Return(existing);
        }
    }

    public async Task<TransferInfo> CompleteAsync(string transferId, string? expectedSha256, CancellationToken ct = default)
    {
        var gate = await EnterAsync(transferId, ct);
        try
        {
            var transfer = await _transfers.GetByIdAsync(transferId, ct)
                ?? throw new KeyNotFoundException("Передача не найдена");
            if (transfer.Direction != TransferDirection.Upload || transfer.State == TransferState.Failed)
                throw new InvalidOperationException("Нельзя завершить эту передачу");
            if (transfer.State == TransferState.Completed)
            {
                if (!string.IsNullOrWhiteSpace(expectedSha256)
                    && !string.Equals(transfer.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Хэш не совпал");
                return transfer;
            }
            if (transfer.State == TransferState.Cancelled)
                throw new InvalidOperationException("Передача отменена");
            if (transfer.Sha256 is { } original)
            {
                if (expectedSha256 != null && !original.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Выбран другой файл");
                expectedSha256 = original;
            }

            var chunkCount = TransferValidator.ChunkCount(transfer.SizeBytes, transfer.ChunkSize);
            for (var index = 0; index < chunkCount; index++)
            {
                if (!transfer.ReceivedChunks.Contains(index))
                    throw new InvalidOperationException($"Получены не все части файла: {transfer.ReceivedChunks.Count}/{chunkCount}");
            }

            transfer.State = TransferState.Verifying;
            var tempFile = Path.Combine(_tempRoot, transfer.Id + ".part");
            if (!File.Exists(tempFile)) throw new InvalidOperationException("Временный файл передачи не найден");
            string sha256;
            var sameVolume = string.Equals(Path.GetPathRoot(Path.GetFullPath(tempFile)),
                Path.GetPathRoot(Path.GetFullPath(_receivedRoot)), StringComparison.OrdinalIgnoreCase);
            var staging = sameVolume ? tempFile : Path.Combine(_receivedRoot, transfer.Id + ".part");
            await using (var fs = OpenSequentialRead(tempFile))
            {
                if (fs.Length != transfer.SizeBytes)
                {
                    await fs.DisposeAsync();
                    transfer.State = TransferState.Failed;
                    transfer.ErrorCode = "SIZE_MISMATCH";
                    await _transfers.FailAsync(transferId, "SIZE_MISMATCH", ct);
                    TryDelete(tempFile);
                    Notify(transfer);
                    throw new InvalidOperationException("Размер файла не совпал");
                }
                sha256 = sameVolume
                    ? Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct))
                    : await CopyAndHashAsync(fs, staging, transfer.SizeBytes, ct);
            }
            try
            {
                if (!string.IsNullOrWhiteSpace(expectedSha256)
                    && !string.Equals(sha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    transfer.State = TransferState.Failed;
                    transfer.ErrorCode = "SHA256_MISMATCH";
                    await _transfers.FailAsync(transferId, "SHA256_MISMATCH", ct);
                    TryDelete(tempFile);
                    Notify(transfer);
                    throw new InvalidOperationException("Хэш не совпал");
                }

                ct.ThrowIfCancellationRequested();
                var finalPath = PublishFile(staging, transfer);
                try
                {
                    // Finish the commit even when the HTTP client disconnects after the rename.
                    await _transfers.CompleteAsync(transferId, transfer.StorageName, sha256, CancellationToken.None);
                }
                catch
                {
                    if (sameVolume) File.Move(finalPath, tempFile);
                    else TryDelete(finalPath);
                    throw;
                }
            }
            finally
            {
                if (!sameVolume) TryDelete(staging);
            }
            if (!sameVolume) TryDelete(tempFile);
            transfer.Sha256 = sha256;
            transfer.ReceivedBytes = transfer.SizeBytes;
            transfer.State = TransferState.Completed;
            Notify(transfer);
            return transfer;
        }
        finally
        {
            Leave(transferId, gate);
        }
    }

    public async Task CancelAsync(string transferId, CancellationToken ct = default)
    {
        var gate = await EnterAsync(transferId, ct);
        try
        {
            var transfer = await _transfers.GetSummaryAsync(transferId, ct)
                ?? throw new KeyNotFoundException("Передача не найдена");
            if (transfer.State == TransferState.Completed)
                throw new InvalidOperationException("Завершенную передачу нельзя отменить");
            var tempFile = Path.Combine(_tempRoot, transfer.Id + ".part");
            if (transfer.State != TransferState.Cancelled)
                await _transfers.CancelAsync(transferId, ct);
            File.Delete(tempFile);
            if (transfer.State == TransferState.Cancelled) return;
            transfer.State = TransferState.Cancelled;
            Notify(transfer);
        }
        finally
        {
            Leave(transferId, gate);
        }
    }

    public Task<TransferInfo?> GetAsync(string transferId, CancellationToken ct = default) =>
        _transfers.GetByIdAsync(transferId, ct);

    public Task<int> ClearHistoryAsync(string? deviceId = null, TransferDirection? direction = null, CancellationToken ct = default) =>
        RemoveHistoryAsync(deviceId, direction, null, ct);

    public async Task<int> ClearExpiredHistoryAsync(CancellationToken ct = default)
    {
        var days = (await _settings.LoadAsync(ct)).TransferHistoryRetentionDays;
        if (days is not (7 or 30 or 90)) return 0;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeMilliseconds();
        return await RemoveHistoryAsync(null, null, cutoff, ct);
    }

    private async Task<int> RemoveHistoryAsync(string? deviceId, TransferDirection? direction, long? beforeUtcMs, CancellationToken ct)
    {
        var removed = await _transfers.ClearHistoryAsync(deviceId, direction, beforeUtcMs, ct);
        if (removed > 0)
        {
            try { HistoryCleared?.Invoke(deviceId); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError($"History notification failed: {ex.GetType().Name}"); }
        }
        return removed;
    }

    public async Task<Stream?> OpenDownloadAsync(string transferId, CancellationToken ct = default)
    {
        var transfer = await _transfers.GetSummaryAsync(transferId, ct);
        if (transfer is null || transfer.Direction != TransferDirection.Download ||
            transfer.State != TransferState.Completed || transfer.StorageName is null)
            return null;
        var storageName = transfer.StorageName;
        if (storageName != Path.GetFileName(storageName) || storageName.Contains("..", StringComparison.Ordinal))
            return null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_receivedRoot));
        var path = Path.GetFullPath(Path.Combine(root, storageName));
        if (!string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase))
            return null;
        if (!File.Exists(path)) return null;
        return OpenSequentialRead(path);
    }

    private sealed class TransferGate
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int Users;
    }

    private async Task<TransferGate> EnterAsync(string id, CancellationToken ct)
    {
        TransferGate gate;
        lock (_transferLocks)
        {
            if (!_transferLocks.TryGetValue(id, out gate!))
                _transferLocks[id] = gate = new TransferGate();
            gate.Users++; // Includes waiters so a new caller cannot bypass an existing queue.
        }
        try
        {
            await gate.Semaphore.WaitAsync(ct);
            return gate;
        }
        catch
        {
            Leave(id, gate, acquired: false);
            throw;
        }
    }

    private void Leave(string id, TransferGate gate, bool acquired = true)
    {
        if (acquired) gate.Semaphore.Release();
        lock (_transferLocks)
        {
            if (--gate.Users != 0) return;
            _transferLocks.Remove(id);
            gate.Semaphore.Dispose();
        }
    }

    private static FileStream OpenSequentialRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static async Task<string> CopyAndHashAsync(Stream input, string path, long size, CancellationToken ct,
        IProgress<long>? progress = null)
    {
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 1, FileOptions.Asynchronous);
        try
        {
            await using var owned = output;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                int count;
                long next = 0;
                while ((count = await input.ReadAsync(buffer.AsMemory(), ct)) != 0)
                {
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    if (progress != null && (Environment.TickCount64 >= next || output.Position == size))
                    {
                        progress.Report(output.Position);
                        next = Environment.TickCount64 + 150;
                    }
                }
                if (output.Length != size) throw new InvalidOperationException("Размер файла изменился во время копирования");
                return Convert.ToHexStringLower(hash.GetHashAndReset());
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    private string PublishFile(string staging, TransferInfo transfer)
    {
        lock (_finalizeLock)
        {
            var name = UniqueName(transfer.OriginalName);
            var path = Path.Combine(_receivedRoot, name);
            File.Move(staging, path);
            transfer.StorageName = name;
            transfer.CompletedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return path;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"CovenPad file cleanup failed: {ex.GetType().Name}");
        }
    }

    private void Notify(TransferInfo transfer)
    {
        if (transfer.State is TransferState.Completed or TransferState.Cancelled or TransferState.Failed)
            _lastProgressNotification.TryRemove(transfer.Id, out _);
        try { TransferChanged?.Invoke(transfer); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"CovenPad transfer notification failed: {ex.GetType().Name}");
        }
    }

    private string UniqueName(string originalName)
    {
        var name = FileNameValidator.Normalize(originalName);
        var candidate = name;
        var baseName = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var counter = 1;
        while (Path.Exists(Path.Combine(_receivedRoot, candidate)))
        {
            candidate = $"{baseName}_{counter}{ext}";
            counter++;
        }
        return candidate;
    }
}
