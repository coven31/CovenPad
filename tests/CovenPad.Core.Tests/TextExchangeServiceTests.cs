using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Services;
using NSubstitute;

namespace CovenPad.Core.Tests;

public sealed class TextExchangeServiceTests
{
    [Fact]
    public async Task SendAsync_PublishesRealtimeEvent()
    {
        var repository = CreateRepository();
        var service = new TextExchangeService(repository);
        TextMessage? received = null;
        service.MessageReceived += message => received = message;

        var sent = await service.SendAsync("device-1", "hello");

        Assert.Same(sent, received);
        Assert.Equal(TransferDirection.Upload, sent.Direction);
        await repository.Received(1).AppendAsync(sent, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendToDeviceAsync_PublishesDownloadForTarget()
    {
        var repository = CreateRepository();
        var service = new TextExchangeService(repository);
        TextMessage? received = null;
        service.MessageReceived += message => received = message;

        var sent = await service.SendToDeviceAsync("device-2", "from Windows");

        Assert.Same(sent, received);
        Assert.Equal("device-2", sent.DeviceId);
        Assert.Equal(TransferDirection.Download, sent.Direction);
    }

    [Fact]
    public async Task SendToDeviceAsync_IsAvailableWithoutPersistentHistory_AndIsDeviceScoped()
    {
        var repository = CreateRepository();
        repository.GetRecentForDeviceAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<TextMessage>());
        var service = new TextExchangeService(repository);

        var sent = await service.SendToDeviceAsync("device-2", "real-time only");
        var recipientMessages = await service.GetRecentForDeviceAsync("device-2");
        var otherMessages = await service.GetRecentForDeviceAsync("device-1");

        var message = Assert.Single(recipientMessages);
        Assert.Equal(sent.Id, message.Id);
        Assert.Equal("real-time only", message.Content);
        Assert.Empty(otherMessages);

        await service.DeleteAsync(sent);
        Assert.Empty(await service.GetRecentForDeviceAsync("device-2"));
    }

    [Fact]
    public async Task RemovalNotificationsAreScopedToTheAffectedDevice()
    {
        var service = new TextExchangeService(CreateRepository());
        var affected = new List<string?>();
        service.MessagesRemoved += affected.Add;
        var first = await service.SendAsync("a", "one");
        var second = await service.SendAsync("b", "two");
        var third = await service.SendToDeviceAsync("b", "three");
        await service.DeleteAsync(first);
        Assert.Null(await service.GetByIdAsync(first.Id));
        await service.ClearForDeviceAsync("b", direction: TransferDirection.Upload);
        Assert.Null(await service.GetByIdAsync(second.Id));
        Assert.Same(third, await service.GetByIdAsync(third.Id));
        await service.ClearAsync();
        Assert.Null(await service.GetByIdAsync(third.Id));
        Assert.Equal(new string?[] { "a", "b", null }, affected);
    }

    private static ITextRepository CreateRepository()
    {
        var repository = Substitute.For<ITextRepository>();
        repository.AppendAsync(Arg.Any<TextMessage>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(call.Arg<TextMessage>()));
        return repository;
    }
}
