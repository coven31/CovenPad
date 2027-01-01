using System.IO;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Desktop.ViewModels;
using NSubstitute;

namespace CovenPad.Desktop.Tests;

public sealed class PublicationQueueTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("CovenPad-test-outbox-").FullName;
    private readonly IFileTransferService _files = Substitute.For<IFileTransferService>();
    private readonly DeviceInfo _device = new() { DisplayName = "Demo phone" };

    private string Sample(string name)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, new byte[128]);
        return path;
    }

    [Fact]
    public async Task SelectionAndDropKeepTheChosenRecipientAndCanCancelTheActiveJob()
    {
        await using var queue = new PublicationQueue(_files);
        string[] input = [Sample("first.bin"), Sample("second.bin"), Sample("third.bin")];
        Assert.Equal(0, queue.Enqueue(_device, input));
        _device.Permissions.Grant(DevicePermission.FileReceive);
        var id = _device.Id;
        var attempts = new List<string>();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _files.CreateDownloadAsync(id, Arg.Any<string>(), Arg.Any<IProgress<long>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var name = call.ArgAt<string>(1);
                attempts.Add(name);
                if (name == input[0])
                {
                    firstStarted.SetResult();
                    await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                }
                return new TransferInfo { OriginalName = name };
            });
        Assert.Equal(3, queue.Enqueue(_device, [.. input, input[0], "relative.txt"]));
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _device.Id = "new-selection";
        Assert.Equal([input[0]], attempts);
        queue.CancelCommand.Execute(queue.Items[1]);
        queue.CancelCommand.Execute(queue.Items[0]);
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([input[0], input[2]], attempts);
        Assert.Empty(queue.Items);
        Assert.All(input, path => Assert.True(File.Exists(path)));
    }

    [Fact]
    public async Task AFailedFileDoesNotBlockLaterFilesAndCanBeRetried()
    {
        await using var queue = new PublicationQueue(_files);
        _device.Permissions.Grant(DevicePermission.FileReceive);
        var missing = Path.Combine(_directory, "retry.txt");
        var valid = Sample("next.txt");
        _files.CreateDownloadAsync(_device.Id, Arg.Any<string>(), Arg.Any<IProgress<long>>(), Arg.Any<CancellationToken>())
            .Returns(new TransferInfo());
        var published = 0;
        queue.Published += _ => published++;
        queue.Enqueue(_device, [missing, valid]);
        await queue.Completion;
        Assert.Equal(1, published);
        var job = Assert.Single(queue.Items);
        Assert.True(job.Failed);
        Sample("retry.txt");
        queue.RetryCommand.Execute(job);
        await queue.Completion;
        Assert.Empty(queue.Items);
        Assert.Equal(2, published);
        _device.RevokedAt = DateTimeOffset.UtcNow;
        Assert.Equal(0, queue.Enqueue(_device, [valid]));
    }

    [Fact]
    public async Task RevokingOneRecipientCancelsOnlyTheirCopyAndPendingItems()
    {
        await using var queue = new PublicationQueue(_files);
        _device.Permissions.Grant(DevicePermission.FileReceive);
        var other = new DeviceInfo { DisplayName = "Other phone" };
        other.Permissions.Grant(DevicePermission.FileReceive);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recipients = new List<string>();
        _files.CreateDownloadAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<long>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var id = call.ArgAt<string>(0);
                recipients.Add(id);
                if (id == _device.Id)
                {
                    started.SetResult();
                    await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                }
                return new TransferInfo { DeviceId = id };
            });
        queue.Enqueue(_device, [Sample("first.bin"), Sample("second.bin")]);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.Enqueue(other, [Sample("other.bin")]);
        Assert.True(queue.CancelForDevice(_device.Id));
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([_device.Id, other.Id], recipients);
        Assert.Empty(queue.Items);
        Assert.Equal(3, Directory.GetFiles(_directory).Length);
    }

    [Fact]
    public async Task RefreshPreservesNewProgressAndOldActiveUploadsBeyondTheRecentHistoryLimit()
    {
        var transfers = Substitute.For<ITransferRepository>();
        var devices = Substitute.For<IDeviceRepository>();
        devices.GetAllAsync().Returns(Task.FromResult<IReadOnlyList<DeviceInfo>>([]));
        var loading = new TaskCompletionSource<IReadOnlyList<TransferInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        transfers.GetRecentAsync(100).Returns(loading.Task);
        var old = new TransferInfo { CreatedAt = 1, State = TransferState.Uploading, SizeBytes = 10 };
        transfers.GetActiveAsync().Returns(Task.FromResult<IReadOnlyList<TransferInfo>>([old]));
        await using var vm = new TransfersViewModel(transfers, _files, devices, Substitute.For<IPairingService>());
        var load = vm.LoadCommand.ExecuteAsync(null);
        vm.ApplyTransfer(new TransferInfo { Id = old.Id, CreatedAt = 1, State = TransferState.Uploading, SizeBytes = 10, ReceivedBytes = 7 });
        loading.SetResult(Enumerable.Range(1, 100).Select(i => new TransferInfo
            { CreatedAt = 10 + i, State = TransferState.Completed }).ToArray());
        await load;
        Assert.Equal(101, vm.TransfersList.Count);
        Assert.True(vm.TransfersList[^1].CanCancel);
        Assert.Equal(70, vm.TransfersList[^1].Percent);
        vm.ApplyTransfer(new TransferInfo { Id = old.Id, CreatedAt = 1, State = TransferState.Completed });
        Assert.Equal(100, vm.TransfersList.Count);
        Assert.DoesNotContain(vm.TransfersList, row => row.Id == old.Id);
    }

    [Fact]
    public void RatesExcludePreviousSessionsAndExpireAfterInactivity()
    {
        var file = new TransferInfo { SizeBytes = 4096, ReceivedBytes = 1024, State = TransferState.Uploading };
        var row = new TransferRow(file, 1000);
        file.ReceivedBytes = 2048;
        row.Update(file, 2000);
        Assert.Contains("1 КиБ/с", row.Progress);
        Assert.Contains("2 с", row.Progress);
        row.ExpireSpeed(13000);
        Assert.DoesNotContain("КиБ/с", row.Progress);
        Assert.Equal(50, row.Percent);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
