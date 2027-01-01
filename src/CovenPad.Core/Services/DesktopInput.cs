using CovenPad.Core.Models;

namespace CovenPad.Core.Services;

/// <summary>Serializes mouse and keyboard commands and bounds the lifetime of a left-button drag.
/// A lost tab, a disconnected phone or a revoked device cannot leave the button held.</summary>
public sealed class DesktopInput : IDisposable
{
    public const int TimeoutMs = 1800;
    private readonly object _gate = new();
    private readonly Func<DesktopPointer, bool> _send;
    private readonly Func<DesktopKeyboard, bool>? _keyboard;
    private readonly Func<bool> _release;
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private readonly Queue<(string Device, Guid Drag)> _ended = new();
    private (string Device, Guid Drag, string? Display)? _owner;
    private long _lastMove;
    private bool _releasing, _disposed;

    public DesktopInput(Func<DesktopPointer, bool> send, Func<bool> release, TimeProvider? clock = null,
        Func<DesktopKeyboard, bool>? keyboard = null)
    {
        _send = send;
        _keyboard = keyboard;
        _release = release;
        _clock = clock ?? TimeProvider.System;
        _timer = _clock.CreateTimer(_ => CheckTimeout(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public bool Send(DesktopPointer command, string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId) || !command.IsValid()) return false;
        lock (_gate)
        {
            if (_disposed) return false;
            if (_owner.HasValue && Remaining() <= TimeSpan.Zero) EndDrag();
            var id = command.DragId.GetValueOrDefault();
            var key = (deviceId, id, command.Monitor);
            if (command.Action == "up")
            {
                // A pagehide keepalive can arrive ahead of the original press.
                RememberEnd(deviceId, id);
                if (_owner != key) return true;
                return EndDrag();
            }
            if (_owner is { } owner)
            {
                if (_releasing || owner != key || command.Action is not ("move" or "hold")) return false;
            }
            else if (command.DragId.HasValue && (command.Action != "down" || _ended.Contains((deviceId, id))))
                return false;

            if (!_send(command))
            {
                if (_owner.HasValue) EndDrag();
                return false;
            }
            if (command.Action == "down") _owner = key;
            if (_owner.HasValue)
            {
                _lastMove = _clock.GetTimestamp();
                _timer.Change(TimeSpan.FromMilliseconds(TimeoutMs), Timeout.InfiniteTimeSpan);
            }
            return true;
        }
    }

    public bool SendKeyboard(DesktopKeyboard command, string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId) || !command.IsValid()) return false;
        lock (_gate)
            return !_disposed && _owner is null && _keyboard?.Invoke(command) == true;
    }

    public void Release(string? deviceId = null)
    {
        lock (_gate)
            if (!_disposed && _owner is { } owner && (deviceId is null || owner.Device == deviceId)) EndDrag();
    }

    private TimeSpan Remaining() => TimeSpan.FromMilliseconds(TimeoutMs) - _clock.GetElapsedTime(_lastMove);

    private void CheckTimeout()
    {
        lock (_gate)
        {
            if (_disposed || !_owner.HasValue) return;
            var remaining = Remaining();
            if (_releasing || remaining <= TimeSpan.Zero) EndDrag();
            else _timer.Change(remaining, Timeout.InfiniteTimeSpan);
        }
    }

    private void RememberEnd(string deviceId, Guid dragId)
    {
        if (_ended.Contains((deviceId, dragId))) return;
        if (_ended.Count >= 64) _ended.Dequeue();
        _ended.Enqueue((deviceId, dragId));
    }

    private bool EndDrag()
    {
        if (_owner is not { } owner) return true;
        RememberEnd(owner.Device, owner.Drag);
        _releasing = !_release();
        if (!_releasing) _owner = null;
        _timer.Change(_releasing ? TimeSpan.FromMilliseconds(250) : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        return !_releasing;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            EndDrag();
            _disposed = true;
            _timer.Dispose();
        }
    }
}
