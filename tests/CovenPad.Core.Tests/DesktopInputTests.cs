using CovenPad.Core.Models;
using CovenPad.Core.Services;
using Microsoft.Extensions.Time.Testing;

namespace CovenPad.Core.Tests;

public sealed class DesktopInputTests
{
    private readonly DesktopPointer _press = new("down", Dx: 0, Dy: 0, Monitor: "left", DragId: Guid.NewGuid());

    [Fact]
    public void DragBlocksUnrelatedInputAndStopsOnTheCorrectDeviceOrDisplayOnly()
    {
        int released = 0;
        using var input = new DesktopInput(_ => true, () => { released++; return true; });
        Assert.True(input.Send(_press, "phone"));
        Assert.False(input.Send(_press with { Action = "move" }, "other"));
        Assert.False(input.Send(_press with { Action = "move", Monitor = "right" }, "phone"));
        Assert.False(input.Send(_press with { Action = "left", DragId = null }, "phone"));
        input.Release("other");
        Assert.Equal(0, released);
        Assert.True(input.Send(_press with { Action = "move", Dx = 42 }, "phone"));
        input.Release("phone");
        input.Release("phone");
        Assert.Equal(1, released);
        Assert.False(input.Send(_press with { Action = "move", Dx = 1 }, "phone"));
        Assert.False(input.Send(_press, "phone"));
        Assert.True(input.Send(_press with { Action = "left", DragId = null }, "phone"));
    }

    [Fact]
    public void StationaryDragTimesOutWhenKeepalivesStopAndFailedReleaseIsRetried()
    {
        var clock = new FakeTimeProvider();
        int attempts = 0;
        using var input = new DesktopInput(_ => true, () => ++attempts > 1, clock);
        Assert.True(input.Send(_press, "phone"));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(input.Send(_press with { Action = "hold" }, "phone"));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, attempts);
        clock.Advance(TimeSpan.FromMilliseconds(850));
        Assert.Equal(1, attempts);
        clock.Advance(TimeSpan.FromMilliseconds(260));
        Assert.Equal(2, attempts);
        Assert.False(input.Send(_press with { Action = "hold" }, "phone"));
    }

    [Fact]
    public void EarlyReleasePreventsDelayedPressAndLostMonitorEndsDrag()
    {
        int released = 0;
        using var input = new DesktopInput(c => c.Action != "move", () => { released++; return true; });
        Assert.True(input.Send(_press with { Action = "up" }, "phone"));
        Assert.False(input.Send(_press, "phone"));
        var next = _press with { DragId = Guid.NewGuid() };
        Assert.True(input.Send(next, "phone"));
        Assert.False(input.Send(next with { Action = "move" }, "phone"));
        Assert.Equal(1, released);
        Assert.True(input.Send(next with { DragId = Guid.NewGuid() }, "phone"));
        input.Dispose();
        Assert.Equal(2, released);
    }
}
