using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using CovenPad.Core.Models;
using CovenPad.Desktop.Services;

namespace CovenPad.Desktop.Tests;

public sealed class FrameTests
{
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
