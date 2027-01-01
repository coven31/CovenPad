using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Desktop.ViewModels;
using CovenPad.Infrastructure.Windows;
using NSubstitute;

namespace CovenPad.Desktop.Tests;

[Collection("WPF")]
public sealed class TextViewModelTests
{
    [Fact]
    public async Task ADelayedRefreshCannotRestoreRemovedMessagesOrDropNewOnes()
    {
        var service = Substitute.For<ITextExchangeService>();
        var devices = Substitute.For<IDeviceRepository>();
        devices.GetAllAsync().Returns(Array.Empty<DeviceInfo>());
        var old = new TextMessage { DeviceId = "a", Content = "deleted" };
        var other = new TextMessage { DeviceId = "b", Content = "retained" };
        var latest = new TextMessage { DeviceId = "a", Content = "new" };
        var pending = new TaskCompletionSource<IReadOnlyList<TextMessage>>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.GetRecentAsync().Returns(pending.Task, Task.FromResult<IReadOnlyList<TextMessage>>([latest, other]));
        using var vm = new TextViewModel(service, devices, new WindowsClipboardService());
        service.MessageReceived += Raise.Event<Action<TextMessage>>(other);
        service.MessageReceived += Raise.Event<Action<TextMessage>>(old);
        var refresh = vm.LoadCommand.ExecuteAsync(null);
        service.MessagesRemoved += Raise.Event<Action<string?>>("a");
        Assert.Same(other, Assert.Single(vm.Messages));
        service.MessageReceived += Raise.Event<Action<TextMessage>>(latest);
        pending.SetResult([old, other]);
        await refresh;
        Assert.Equal(new[] { latest, other }, vm.Messages);
        await service.Received(2).GetRecentAsync();
        service.GetRecentAsync().Returns(Array.Empty<TextMessage>());
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Empty(vm.Messages);
    }

    [Fact]
    public async Task SendingRechecksTheRecipientAndPreservesAnUnsentDraft()
    {
        var service = Substitute.For<ITextExchangeService>();
        var devices = Substitute.For<IDeviceRepository>();
        var device = new DeviceInfo { DisplayName = "Demo phone" };
        device.Permissions.Grant(DevicePermission.TextReceive);
        devices.GetByIdAsync(device.Id).Returns(new DeviceInfo { Id = device.Id });
        using var vm = new TextViewModel(service, devices, new WindowsClipboardService())
        {
            SelectedDevice = device, TextInput = "draft"
        };
        await vm.SendMessageCommand.ExecuteAsync(null);
        Assert.Equal("draft", vm.TextInput);
        Assert.Null(vm.SelectedDevice);
        await service.DidNotReceiveWithAnyArgs().SendToDeviceAsync(default!, default!);
        devices.GetByIdAsync(device.Id).Returns(device);
        vm.SelectedDevice = device;
        await vm.SendMessageCommand.ExecuteAsync(null);
        await service.Received().SendToDeviceAsync(device.Id, "draft");
        Assert.Empty(vm.TextInput);
    }
}
