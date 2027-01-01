using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;

namespace CovenPad.Server;

/// <summary>Share the capture budget between viewers. A viewer arriving just after another
/// keeps its turn until the next available slot. Network writes never hold the queue.</summary>
internal sealed class DesktopFrameQueue(IDeviceRepository devices, IRemoteDesktopService desktop)
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    public async ValueTask<DesktopCapture?> CaptureAsync(string deviceId, int? maxEdge, string? monitor,
        int quality, CancellationToken ct, DesktopFrameTimer? timer = null, DateTimeOffset? expires = null)
    {
        if (!await _turn.WaitAsync(250, ct)) return new DesktopCapture(null, Throttled: true);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                // The device cached at the start of the HTTP request can be out of date
                // after waiting for a turn or serving earlier frames in the same response.
                var device = await devices.GetByIdAsync(deviceId, ct);
                if (device?.IsTrusted != true || !device.Permissions.Has(DevicePermission.DesktopControl)
                    || expires <= DateTimeOffset.UtcNow) return null;
                ct.ThrowIfCancellationRequested();
                var capture = desktop.CaptureFrame(maxEdge, monitor, quality);
                if (!capture.Throttled || attempt > 0 || capture.RetryAfter <= TimeSpan.Zero) return capture;

                // Streams already own a timer. Single-image clients need one only under contention.
                using var temporary = timer is null ? new DesktopFrameTimer() : null;
                await (timer ?? temporary!).DelayAsync(capture.RetryAfter.TotalMilliseconds, ct);
            }
        }
        finally { _turn.Release(); }
    }
}
