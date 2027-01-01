using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CovenPad.Server;

// Task.Delay can round a 5 ms wait to a full Windows timer tick (~15.6 ms).
// Use a single high-resolution timer per active stream, without spinning or changing
// the system timer resolution for other applications.
internal sealed class DesktopFrameTimer : WaitHandle
{
    private readonly bool _precise;

    public DesktopFrameTimer()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)) return;
        const uint highResolution = 2, synchronizeAndModify = 0x00100002;
        SafeWaitHandle = CreateWaitableTimerExW(0, 0, highResolution, synchronizeAndModify);
        _precise = !SafeWaitHandle.IsInvalid;
    }

    public async ValueTask DelayAsync(double milliseconds, CancellationToken ct)
    {
        if (milliseconds <= 0) return;
        // Negative due times are relative, in 100 ns units.
        var due = -Math.Max(1L, (long)(milliseconds * TimeSpan.TicksPerMillisecond));
        if (!_precise || !SetWaitableTimer(SafeWaitHandle, in due, 0, 0, 0, false))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(milliseconds), ct);
            return;
        }

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(this, static (state, _) =>
            ((TaskCompletionSource)state!).TrySetResult(), ready, Timeout.Infinite, executeOnlyOnce: true);
        try { await ready.Task.WaitAsync(ct); }
        finally { wait.Unregister(null); }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period,
        nint completion, nint argument, bool resume);
}
