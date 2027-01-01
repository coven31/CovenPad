using CovenPad.Core.Models;
using CovenPad.Core.Services;
using Microsoft.Extensions.Time.Testing;

namespace CovenPad.Core.Tests;

public class TimerServiceTests
{
    [Fact]
    public async Task StartTimer_CreatesActiveTimer()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = new TimerService(time);
        var timer = await service.StartAsync(TimeSpan.FromMinutes(5), TimerActionType.PauseMedia);
        Assert.Equal(TimerStatus.Active, timer.Status);
        Assert.True(timer.RemainingSeconds > 0);
    }

    [Fact]
    public async Task CancelTimer_SetsCancelled()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = new TimerService(time);
        var timer = await service.StartAsync(TimeSpan.FromMinutes(5), TimerActionType.PauseMedia);
        await service.CancelAsync();
        var current = await service.GetAsync();
        Assert.Equal(TimerStatus.Cancelled, current!.Status);
    }

    [Fact]
    public async Task ExtendTimer_IncreasesEndsAt()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = new TimerService(time);
        var timer = await service.StartAsync(TimeSpan.FromMinutes(5), TimerActionType.PauseMedia);
        var before = timer.EndsAtUtc;
        await service.ExtendAsync(TimeSpan.FromMinutes(15));
        var current = await service.GetAsync();
        Assert.True(current!.EndsAtUtc > before);
    }

    [Fact]
    public async Task Timer_CompletesAfterDuration()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = new TimerService(time);
        var timer = await service.StartAsync(TimeSpan.FromMinutes(5), TimerActionType.PauseMedia);
        time.Advance(TimeSpan.FromMinutes(6));
        await Task.Delay(50); // let the async run loop observe
        var current = await service.GetAsync();
        Assert.Equal(TimerStatus.Completed, current!.Status);
    }

    [Fact]
    public async Task ExtendTimer_ReschedulesExecution()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = new TimerService(time);
        await service.StartAsync(TimeSpan.FromMinutes(5), TimerActionType.PauseMedia);
        await service.ExtendAsync(TimeSpan.FromMinutes(10));

        time.Advance(TimeSpan.FromMinutes(6));
        await Task.Delay(50);
        Assert.Equal(TimerStatus.Active, (await service.GetAsync())!.Status);

        time.Advance(TimeSpan.FromMinutes(10));
        await Task.Delay(50);
        Assert.Equal(TimerStatus.Completed, (await service.GetAsync())!.Status);
    }

    [Fact]
    public async Task RemainingSeconds_UsesInjectedTimeProvider()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = new TimerService(time);
        await service.StartAsync(TimeSpan.FromMinutes(5), TimerActionType.PauseMedia);
        time.Advance(TimeSpan.FromMinutes(2));

        var current = await service.GetAsync();
        Assert.Equal(180, current!.RemainingSeconds);
    }

    [Fact]
    public async Task StartTimer_RejectsNonPositiveDuration()
    {
        var service = new TimerService(TimeProvider.System);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.StartAsync(TimeSpan.Zero, TimerActionType.PauseMedia));
    }

    [Fact]
    public async Task Timer_RejectsNegativeFadeAndExtension()
    {
        var service = new TimerService(TimeProvider.System);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.StartAsync(TimeSpan.FromMinutes(1), TimerActionType.FadeOutAndPause, -1));
        var timer = await service.StartAsync(TimeSpan.FromMinutes(1), TimerActionType.PauseMedia);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ExtendAsync(TimeSpan.Zero));
        Assert.Equal(TimerStatus.Active, timer.Status);
    }
}
