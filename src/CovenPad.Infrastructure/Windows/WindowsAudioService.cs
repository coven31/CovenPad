using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using NAudio.CoreAudioApi;

namespace CovenPad.Infrastructure.Windows;

/// <summary>
/// Windows audio service via NAudio CoreAudioApi.
/// COM objects are created and used on the SAME thread per operation to avoid
/// cross-apartment InvalidCastException (Kestrel threads vs UI thread).
/// Change notifications use a low-frequency poll active only while subscribed.
/// </summary>
public sealed class WindowsAudioService : IAudioService, IDisposable
{
    private readonly object _lock = new();
    private Timer? _pollTimer;
    private Action<AudioSnapshot>? _snapshotChanged;
    private bool _disposed;
    // Opaque session IDs exposed to clients; raw SessionIdentifiers never leave the process.
    private readonly Dictionary<string, string> _opaqueToReal = new();
    private readonly Dictionary<string, string> _realToOpaque = new();
    private Action? _sessionsChanged;
    private string? _sessionsSignature;
    private AudioSnapshot? _lastSnapshot;
    private int _pollInProgress;

    private string GetOpaqueId(string realId)
    {
        lock (_lock)
        {
            if (_realToOpaque.TryGetValue(realId, out var existing)) return existing;
            var opaque = Guid.NewGuid().ToString("N")[..8];
            _opaqueToReal[opaque] = realId;
            _realToOpaque[realId] = opaque;
            return opaque;
        }
    }

    private string? ResolveRealId(string opaqueId)
    {
        lock (_lock) return _opaqueToReal.TryGetValue(opaqueId, out var real) ? real : null;
    }

    public event Action<AudioSnapshot>? SnapshotChanged
    {
        add { _snapshotChanged += value; EnsurePolling(); }
        remove { _snapshotChanged -= value; StopPollingIfUnused(); }
    }
    public event Action? SessionsChanged
    {
        add { _sessionsChanged += value; EnsurePolling(); }
        remove { _sessionsChanged -= value; StopPollingIfUnused(); }
    }

    private void EnsurePolling()
    {
        lock (_lock)
        {
            if (_pollTimer is not null || _disposed) return;
            _pollTimer = new Timer(_ => PollSnapshot(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        }
    }

    private void StopPollingIfUnused()
    {
        lock (_lock)
        {
            if (_snapshotChanged is not null || _sessionsChanged is not null || _pollTimer is null) return;
            _pollTimer.Dispose();
            _pollTimer = null;
            _lastSnapshot = null;
            _sessionsSignature = null;
        }
    }

    private void PollSnapshot()
    {
        if (_disposed || Interlocked.Exchange(ref _pollInProgress, 1) == 1) return;
        try
        {
            try
            {
                var snap = ReadSnapshot();
                if (!SnapshotEquals(_lastSnapshot, snap))
                {
                    _lastSnapshot = snap;
                    _snapshotChanged?.Invoke(snap);
                }
            }
            catch (Exception ex) { LogError("read snapshot", ex); }

            try
            {
                var sessions = GetSessionsAsync().GetAwaiter().GetResult();
                var signature = string.Join(";", sessions.Select(s => $"{s.SessionId}:{s.Volume}:{s.Muted}:{s.Active}"));
                if (_sessionsSignature != signature)
                {
                    _sessionsSignature = signature;
                    _sessionsChanged?.Invoke();
                }
            }
            catch (Exception ex) { LogError("read sessions", ex); }
        }
        finally
        {
            Interlocked.Exchange(ref _pollInProgress, 0);
        }
    }

    private static bool SnapshotEquals(AudioSnapshot? left, AudioSnapshot right) =>
        left is not null
        && left.MasterVolume == right.MasterVolume
        && left.Muted == right.Muted
        && left.OutputDeviceId == right.OutputDeviceId
        && left.OutputDeviceName == right.OutputDeviceName;

    private static void LogError(string operation, Exception ex) =>
        System.Diagnostics.Trace.TraceError($"CovenPad audio {operation} failed: {ex.GetType().Name}");

    private static T WithDefaultDevice<T>(Func<MMDevice, T> func)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return func(device);
    }

    private AudioSnapshot ReadSnapshot()
    {
        return WithDefaultDevice(device =>
        {
            var vol = device.AudioEndpointVolume;
            var scalar = vol.MasterVolumeLevelScalar;
            return new AudioSnapshot
            {
                MasterVolume = (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100),
                Muted = vol.Mute,
                OutputDeviceId = device.ID,
                OutputDeviceName = device.FriendlyName
            };
        });
    }

    public Task<AudioSnapshot> GetSnapshotAsync(CancellationToken ct = default) =>
        Task.FromResult(ReadSnapshot());

    public Task SetMasterVolumeAsync(int value, CancellationToken ct = default)
    {
        value = Math.Clamp(value, 0, 100);
        WithDefaultDevice(device =>
        {
            device.AudioEndpointVolume.MasterVolumeLevelScalar = value / 100f;
            return true;
        });
        return Task.CompletedTask;
    }

    public Task SetMuteAsync(bool muted, CancellationToken ct = default)
    {
        WithDefaultDevice(device =>
        {
            device.AudioEndpointVolume.Mute = muted;
            return true;
        });
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AudioSessionInfo>> GetSessionsAsync(CancellationToken ct = default)
    {
        var result = new List<AudioSessionInfo>();
        try
        {
            WithDefaultDevice(device =>
            {
                var sessions = device.AudioSessionManager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    var simpleVolume = session.SimpleAudioVolume;
                    string realId;
                    try { realId = session.GetSessionIdentifier; }
                    catch { realId = $"session_{i}"; }
                    // Human-readable name (process product name / "Системные звуки"),
                    // never a raw GUID, device path, or system resource string.
                    var displayName = AudioSessionDisplayResolver.ResolveDisplayName(session);
                    result.Add(new AudioSessionInfo
                    {
                        SessionId = GetOpaqueId(realId), // opaque internal id for the client
                        DisplayName = displayName,
                        Volume = (int)Math.Round(Math.Clamp(simpleVolume.Volume, 0f, 1f) * 100),
                        Muted = simpleVolume.Mute,
                        Active = true
                    });
                }
                return true;
            });
        }
        catch (Exception ex) { LogError("enumerate sessions", ex); }
        return Task.FromResult<IReadOnlyList<AudioSessionInfo>>(result);
    }

    public Task<bool> SetSessionVolumeAsync(string sessionId, int value, CancellationToken ct = default)
    {
        value = Math.Clamp(value, 0, 100);
        var realId = ResolveRealId(sessionId);
        if (realId is null) return Task.FromResult(false);
        return Task.FromResult(WithDefaultDevice(device =>
        {
            var session = FindSession(device, realId);
            if (session is null) return false;
            session.SimpleAudioVolume.Volume = value / 100f;
            return true;
        }));
    }

    public Task<bool> SetSessionMuteAsync(string sessionId, bool muted, CancellationToken ct = default)
    {
        var realId = ResolveRealId(sessionId);
        if (realId is null) return Task.FromResult(false);
        return Task.FromResult(WithDefaultDevice(device =>
        {
            var session = FindSession(device, realId);
            if (session is null) return false;
            session.SimpleAudioVolume.Mute = muted;
            return true;
        }));
    }

    private static AudioSessionControl? FindSession(MMDevice device, string sessionId)
    {
        var sessions = device.AudioSessionManager.Sessions;
        for (var i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            string id;
            try { id = s.GetSessionIdentifier; } catch { id = $"session_{i}"; }
            if (id == sessionId) return s;
        }
        return null;
    }

    public Task<IReadOnlyList<AudioOutputDeviceInfo>> GetOutputDevicesAsync(CancellationToken ct = default)
    {
        var result = new List<AudioOutputDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var collection = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            string? defaultId = null;
            try { defaultId = WithDefaultDevice(d => d.ID); }
            catch (Exception ex) { LogError("read default output device", ex); }
            foreach (var device in collection)
            {
                result.Add(new AudioOutputDeviceInfo { Id = device.ID, Name = device.FriendlyName, IsDefault = device.ID == defaultId });
            }
        }
        catch (Exception ex) { LogError("enumerate output devices", ex); }
        return Task.FromResult<IReadOnlyList<AudioOutputDeviceInfo>>(result);
    }

    public void Dispose()
    {
        _disposed = true;
        _pollTimer?.Dispose();
        _pollTimer = null;
        _lastSnapshot = null;
    }
}
