namespace CovenPad.Core.Models;

public readonly record struct DesktopPoint(int X, int Y);

public sealed record DesktopMonitor(string Id, int Width, int Height, bool Primary)
{
    public static bool ValidId(string? id) => id is null || (id.Length is > 0 and <= 128 &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
}

// Width, height and cursor use physical desktop pixels, independent of the encoded JPEG size.
public sealed record DesktopFrame(byte[] Jpeg, int Width, int Height, DesktopPoint? Cursor,
    Guid? FrameId = null, string? Monitor = null);

/// <summary>Direct input uses normalized X/Y. Touchpad input uses signed pixel deltas.</summary>
public sealed record DesktopPointer(string? Action, double? X = null, double? Y = null, int? Dx = null, int? Dy = null,
    string? Monitor = null, int? Wheel = null, Guid? DragId = null)
{
    public bool IsValid()
    {
        if (!DesktopMonitor.ValidId(Monitor) || DragId == Guid.Empty) return false;
        if (Action is not ("move" or "left" or "right" or "double" or "wheel" or "down" or "hold" or "up")) return false;
        if (Action == "wheel")
            return X is null && Y is null && Dx == 0 && Dy == 0 && DragId is null && Wheel is >= -1200 and <= 1200 and not 0;
        if (Wheel.HasValue) return false;
        if (Action is "up" or "hold")
            return DragId.HasValue && X is null && Y is null && Dx == 0 && Dy == 0;
        if (Action == "down" && !DragId.HasValue || DragId.HasValue && Action is not ("down" or "move")) return false;
        if (Dx is null && Dy is null) return X is >= 0 and <= 1 && Y is >= 0 and <= 1;
        if (X is not null || Y is not null) return false;
        return Action == "move"
            ? Dx is >= -65535 and <= 65535 && Dy is >= -65535 and <= 65535
            : Dx == 0 && Dy == 0;
    }

    // A null target means click in place. Never send a compensating move for a touchpad click.
    public bool TryResolve(int width, int height, DesktopPoint cursor, out DesktopPoint? target)
    {
        target = null;
        if (width <= 0 || height <= 0 || !IsValid()) return false;
        if (X is double x && Y is double y)
        {
            target = new((int)Math.Round(x * (width - 1)), (int)Math.Round(y * (height - 1)));
            return true;
        }

        // Never perform a relative action on a display the client cannot see.
        if (cursor.X < 0 || cursor.Y < 0 || cursor.X >= width || cursor.Y >= height) return false;
        if (Action == "move")
            target = new(Math.Clamp(cursor.X + Dx!.Value, 0, width - 1),
                         Math.Clamp(cursor.Y + Dy!.Value, 0, height - 1));
        return true;
    }
}
