using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;

namespace CovenPad.Core.Services;

public sealed class TimerService : ITimerService, IDisposable
{
    private readonly TimeProvider _time;
    private readonly IMediaService? _media;
    private readonly IAudioService? _audio;
    private readonly object _lock = new();
    private TimerInfo? _current;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public event Action<TimerInfo?>? TimerChanged;

    public TimerService(TimeProvider time, IMediaService? media = null, IAudioService? audio = null)
    {
        _time = time;
        _media = media;
        _audio = audio;
    }

    public Task<TimerInfo> StartAsync(TimeSpan duration, TimerActionType action, int fadeSeconds = 0, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        if (fadeSeconds < 0) throw new ArgumentOutOfRangeException(nameof(fadeSeconds));
        lock (_lock)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
            _current = new TimerInfo
            {
                CreatedAtUtc = now,
                EndsAtUtc = now + (long)duration.TotalMilliseconds,
                ActionType = action,
                FadeDurationSeconds = fadeSeconds,
                Status = TimerStatus.Active
            };
            _cts = new CancellationTokenSource();
            _ = RunAsync(_current, _cts.Token);
        }
        RefreshRemaining(_current);
        TimerChanged?.Invoke(_current);
        return Task.FromResult(_current);
    }

    public Task ExtendAsync(TimeSpan by, CancellationToken ct = default)
    {
        if (by <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(by));
        lock (_lock)
        {
            if (_current is null || _current.Status != TimerStatus.Active)
                throw new InvalidOperationException("Нет активного таймера");
            if (_time.GetUtcNow().ToUnixTimeMilliseconds() >= _current.EndsAtUtc)
                throw new InvalidOperationException("Срок таймера уже наступил");
            _current.EndsAtUtc += (long)by.TotalMilliseconds;
            RefreshRemaining(_current);
        }
        TimerChanged?.Invoke(_current);
        return Task.CompletedTask;
    }

    public Task CancelAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_current is null) return Task.CompletedTask;
            _current.Status = TimerStatus.Cancelled;
            _cts?.Cancel();
        }
        TimerChanged?.Invoke(_current);
        return Task.CompletedTask;
    }

    public Task<TimerInfo?> GetAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_current is not null) RefreshRemaining(_current);
            return Task.FromResult(_current);
        }
    }

    private void RefreshRemaining(TimerInfo? timer)
    {
        if (timer is null) return;
        timer.RemainingSeconds = timer.Status == TimerStatus.Active
            ? Math.Max(0, (timer.EndsAtUtc - _time.GetUtcNow().ToUnixTimeMilliseconds() + 999) / 1000)
            : null;
    }

    private async Task RunAsync(TimerInfo timer, CancellationToken ct)
    {
        try
        {
            // Re-read EndsAtUtc after every delay. ExtendAsync may extend the timer
            // while the previous delay is still pending; the old deadline must not
            // execute the action in that case.
            while (true)
            {
                TimeSpan delay;
                lock (_lock)
                {
                    if (_current?.Id != timer.Id || _current.Status != TimerStatus.Active) return;
                    delay = TimeSpan.FromMilliseconds(timer.EndsAtUtc - _time.GetUtcNow().ToUnixTimeMilliseconds());
                    if (delay <= TimeSpan.Zero) break;
                }
                await Task.Delay(delay, _time, ct);
            }

            if (ct.IsCancellationRequested) return;
            lock (_lock)
            {
                if (_current?.Id != timer.Id || _current.Status != TimerStatus.Active) return;
                if (timer.FadeDurationSeconds <= 0 || timer.ActionType != TimerActionType.FadeOutAndPause)
                    _current.Status = TimerStatus.Completed;
                RefreshRemaining(_current);
            }
            if (timer.FadeDurationSeconds > 0 && timer.ActionType == TimerActionType.FadeOutAndPause)
            {
                await FadeOutAsync(timer.FadeDurationSeconds, ct);
            }
            await ExecuteActionAsync(timer.ActionType, ct);
            lock (_lock)
            {
                if (_current?.Id == timer.Id)
                {
                    _current.Status = TimerStatus.Completed;
                    RefreshRemaining(_current);
                }
            }
            TimerChanged?.Invoke(_current);
        }
        catch (OperationCanceledException) { /* cancelled */ }
    }

    private async Task FadeOutAsync(int fadeSeconds, CancellationToken ct)
    {
        if (_audio is null) return;
        try
        {
            var snapshot = await _audio.GetSnapshotAsync(ct);
            var startVolume = snapshot.MasterVolume;
            var steps = Math.Max(1, fadeSeconds);
            for (var i = 1; i <= steps; i++)
            {
                ct.ThrowIfCancellationRequested();
                var volume = (int)(startVolume * (1.0 - (double)i / steps));
                await _audio.SetMasterVolumeAsync(Math.Max(0, volume), ct);
                await Task.Delay(TimeSpan.FromSeconds(1), _time, ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* audio unavailable during fade */ }
    }

    private async Task ExecuteActionAsync(TimerActionType action, CancellationToken ct)
    {
        try
        {
            switch (action)
            {
                case TimerActionType.PauseMedia:
                case TimerActionType.StopMedia:
                case TimerActionType.FadeOutAndPause:
                    if (_media is not null) await _media.PauseAsync(ct);
                    break;
                case TimerActionType.MuteAudio:
                    if (_audio is not null) await _audio.SetMuteAsync(true, ct);
                    break;
            }
        }
        catch { /* best effort */ }
    }

    public void Dispose()
    {
        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
