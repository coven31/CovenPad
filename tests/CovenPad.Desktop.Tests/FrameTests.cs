using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using CovenPad.Core.Models;
using CovenPad.Desktop.Services;

namespace CovenPad.Desktop.Tests;

public sealed class FrameTests
{
    [Fact]
    public void PacerAcceptsSixtyFramesWithTimerJitterAndDoesNotBankIdleTime()
    {
        var clock = new DesktopFramePacer();
        long Ticks(long ms) => ms * Stopwatch.Frequency / 1000;
        for (var n = 0; n < 180; n++)
        {
            long now = Ticks(n * 1000 / 60 + (n % 3 == 2 ? 3 : 0));
            Assert.True(clock.TryBegin(now, out var ready));
            Assert.Equal(TimeSpan.Zero, ready);
            Assert.False(clock.TryBegin(now, out var delay));
            Assert.InRange(delay.TotalMilliseconds, 8, 17);
        }
        Assert.True(clock.TryBegin(Ticks(30_000), out _));
        Assert.False(clock.TryBegin(Ticks(30_001), out _));
        var accepted = Enumerable.Range(1, 10_000).Count(ms => clock.TryBegin(Ticks(30_000 + ms), out _));
        Assert.InRange(accepted, 599, 600);
    }

    [Fact]
    public void WindowsTextUsesBalancedUnicodeStrokesIncludingSurrogatePairs()
    {
        Assert.Equal(IntPtr.Size == 8 ? 40 : 28, Marshal.SizeOf<WindowsRemoteDesktopService.Input>());
        const string text = "Ёё A 🌍";
        var keys = WindowsRemoteDesktopService.BuildKeyboardInputs(new("A", text));
        Assert.Equal(text.Length * 2, keys.Length);
        for (var i = 0; i < keys.Length; i++)
        {
            Assert.Equal(1u, keys[i].Type);
            Assert.Equal(0, keys[i].Keyboard.VirtualKey);
            Assert.Equal(text[i / 2], (char)keys[i].Keyboard.Scan);
            Assert.Equal(i % 2 == 0 ? 4u : 6u, keys[i].Keyboard.Flags);
            Assert.Equal(i % 2, WindowsRemoteDesktopService.MissingKeyUps(keys, i).Length);
        }
        Assert.Empty(WindowsRemoteDesktopService.BuildKeyboardInputs(new("A", "text", "Enter")));
    }

    [Fact]
    public void SpecialKeysAreCompletePressesAndPartialShortcutsReleaseOnlyHeldKeys()
    {
        foreach (var (key, code) in new[] { ("Enter", 13), ("Backspace", 8), ("Escape", 27), ("Tab", 9),
                     ("ArrowLeft", 37), ("ArrowUp", 38), ("ArrowRight", 39), ("ArrowDown", 40), ("Delete", 46) })
        {
            var strokes = WindowsRemoteDesktopService.BuildKeyboardInputs(new("A", Key: key));
            Assert.Equal(2, strokes.Length);
            Assert.All(strokes, s => Assert.Equal(code, s.Keyboard.VirtualKey));
            Assert.Equal(code >= 37 ? 1u : 0u, strokes[0].Keyboard.Flags);
            Assert.Equal(strokes[0].Keyboard.Flags | 2, strokes[1].Keyboard.Flags);
        }
        foreach (var letter in "ACXVZY")
        {
            var keys = WindowsRemoteDesktopService.BuildKeyboardInputs(new("A", Key: $"Ctrl+{letter}"));
            Assert.Equal(new ushort[] { 17, letter, letter, 17 }, keys.Select(i => i.Keyboard.VirtualKey));
            Assert.Equal(new uint[] { 0, 0, 2, 2 }, keys.Select(i => i.Keyboard.Flags));
            for (var count = 0; count <= keys.Length; count++)
            {
                var up = WindowsRemoteDesktopService.MissingKeyUps(keys, count);
                Assert.Equal(count switch { 0 or 4 => 0, 2 => 2, _ => 1 }, up.Length);
                Assert.All(up, k => Assert.Equal(2u, k.Keyboard.Flags));
                if (up.Length > 0) Assert.Equal(17, up[^1].Keyboard.VirtualKey);
            }
        }
    }

    [Theory]
    [InlineData(3840, 2160, 1280, 1280, 720)]
    [InlineData(1080, 1920, 1024, 576, 1024)]
    [InlineData(800, 600, 1920, 800, 600)]
    public void EncoderReusesOnlyUnchangedImagesAndTracksTheCursorSeparately(int width, int height, int edge, int w, int h)
    {
        using var encoder = new DesktopFrameEncoder();
        using var surface = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using var canvas = Graphics.FromImage(surface);
        canvas.Clear(Color.CornflowerBlue);
        var first = encoder.Encode(surface, "A", new(1, 2), edge, 60);
        using var stream = new MemoryStream(first.Jpeg);
        using var jpeg = Image.FromStream(stream);
        Assert.Equal(new Size(w, h), jpeg.Size);
        var same = encoder.Encode(surface, "A", new(4, 5), edge, 60);
        Assert.Same(first.Jpeg, same.Jpeg);
        Assert.Equal(first.FrameId, same.FrameId);
        Assert.Equal(new DesktopPoint(4, 5), same.Cursor);
        canvas.FillRectangle(Brushes.Crimson, width - 18, height - 18, 18, 18);
        var changed = encoder.Encode(surface, "A", null, edge, 60);
        Assert.NotEqual(first.FrameId, changed.FrameId);
        Assert.NotEqual(first.Jpeg, changed.Jpeg);
        var detailed = encoder.Encode(surface, "A", null, edge, 90);
        Assert.NotEqual(changed.FrameId, detailed.FrameId);
        var secondary = encoder.Encode(surface, "B", null, edge, 90);
        Assert.NotEqual(detailed.FrameId, secondary.FrameId);
        Assert.NotEqual(secondary.FrameId, encoder.Encode(surface, "B", null, 640, 90).FrameId);
    }

    [Fact]
    public void SecondaryDisplayExactPhysicalTargetAndWheelAreBoundedWithoutInvokingWindows()
    {
        var left = new Rectangle(-1920, -180, 1920, 1080);
        var desktop = new Rectangle(-1920, -180, 4480, 1620);
        var press = new DesktopPointer("down", 1, 1, Monitor: "left", DragId: Guid.NewGuid());
        var inputs = WindowsRemoteDesktopService.BuildInputs(press, left, desktop, new(2020, 0));
        Assert.Equal(2, inputs.Length);
        Assert.Equal(0xC001u, inputs[0].Mouse.Flags);
        Assert.Equal(1919, inputs[0].Mouse.X * desktop.Width / 65536);
        Assert.Equal(1079, inputs[0].Mouse.Y * desktop.Height / 65536);
        Assert.Equal(0x0002u, inputs[1].Mouse.Flags);
        var wheel = new DesktopPointer("wheel", Dx: 0, Dy: 0, Wheel: -240);
        var impulse = Assert.Single(WindowsRemoteDesktopService.BuildInputs(wheel, left, desktop, new(100, 100)));
        Assert.Equal(0x0800u, impulse.Mouse.Flags);
        Assert.Equal(-240, unchecked((int)impulse.Mouse.Data));
        Assert.Empty(WindowsRemoteDesktopService.BuildInputs(wheel, left, desktop, new(1999, 0)));
        Assert.Empty(WindowsRemoteDesktopService.BuildInputs(press, left, Rectangle.Empty, new(0, 0)));
    }
}
