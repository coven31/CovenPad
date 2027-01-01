using CovenPad.Core.Models;

namespace CovenPad.Core.Tests;

public sealed class DesktopPointerTests
{
    [Fact]
    public void Touchpad_MovesFromLiveCursor_EvenAfterPhysicalMouseMoved()
    {
        var move = new DesktopPointer("move", Dx: -34, Dy: 18);
        Assert.True(move.TryResolve(1920, 1080, new(714, 351), out var first));
        Assert.Equal(new DesktopPoint(680, 369), first);
        Assert.True(move.TryResolve(1920, 1080, new(1250, 600), out var second));
        Assert.Equal(new DesktopPoint(1216, 618), second);
    }

    [Theory]
    [InlineData("left")]
    [InlineData("double")]
    [InlineData("right")]
    public void Touchpad_ClickNeverRequestsAMove(string action)
    {
        var click = new DesktopPointer(action, Dx: 0, Dy: 0);
        Assert.True(click.TryResolve(2560, 1440, new(945, 730), out var target));
        Assert.Null(target);
    }

    [Fact]
    public void Touchpad_ClampsMovementToPrimaryAndRejectsInputOnOtherMonitors()
    {
        var move = new DesktopPointer("move", Dx: 400, Dy: -400);
        Assert.True(move.TryResolve(1920, 1080, new(1890, 41), out var target));
        Assert.Equal(new DesktopPoint(1919, 0), target);
        Assert.False(move.TryResolve(1920, 1080, new(-10, 0), out _));
        Assert.False(new DesktopPointer("right", Dx: 0, Dy: 0).TryResolve(1920, 1080, new(1920, 48), out _));
    }

    [Fact]
    public void DirectTouch_TargetsTheDisplayedPointRegardlessOfCursor()
    {
        var click = new DesktopPointer("left", 0, 1);
        Assert.True(click.TryResolve(1920, 1080, new(-200, 99), out var target));
        Assert.Equal(new DesktopPoint(0, 1079), target);
    }
}
