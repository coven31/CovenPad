using System.Diagnostics;

namespace CovenPad.Desktop.Services;

/// <summary>One capture budget shared by the viewers, called under the capture lock.</summary>
internal sealed class DesktopFramePacer
{
    private static readonly long Period = (Stopwatch.Frequency + 59) / 60;
    private long _last = -Period;
    private long _earliest = -Period;

    public bool TryBegin(long timestamp, out TimeSpan retryAfter)
    {
        var next = Math.Max(_earliest, _last + Period / 2);
        if (timestamp < next)
        {
            retryAfter = Stopwatch.GetElapsedTime(timestamp, next);
            return false;
        }
        retryAfter = TimeSpan.Zero;
        // Windows timers can vary by one tick (~15.6 ms). Keep the long-term 60 Hz
        // budget, with at most one frame of jitter and no bursts after an idle period.
        _last = timestamp;
        _earliest = Math.Max(_earliest + Period, timestamp);
        return true;
    }
}
