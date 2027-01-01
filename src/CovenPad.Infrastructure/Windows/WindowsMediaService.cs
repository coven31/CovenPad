using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using Windows.Media.Control;

namespace CovenPad.Infrastructure.Windows;

/// <summary>Windows Media Control via the WinRT system media session manager.</summary>
public sealed class WindowsMediaService : IMediaService, IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private readonly object _lock = new();
    private string? _selectedSessionId;
    private int _snapshotNotificationPending;
    private readonly Dictionary<string, TimelineFallback> _fallbackTimestamps = new();
    private bool _disposed;

    public event Action<MediaSnapshot?>? SnapshotChanged;
    public event Action? SessionsChanged;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_disposed || _manager is not null) return;
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct);
        _manager.SessionsChanged += OnSessionsChanged;
        _manager.CurrentSessionChanged += OnCurrentSessionChanged;
        AttachToCurrentSession();
    }

    public async Task<MediaSnapshot?> GetSnapshotAsync(CancellationToken ct = default)
    {
        var session = ResolveSession();
        return session is null ? null : await BuildSnapshotAsync(session, ct);
    }

    public async Task<IReadOnlyList<MediaSnapshot>> GetSessionsAsync(CancellationToken ct = default)
    {
        var result = new List<MediaSnapshot>();
        if (_manager is null) return result;
        try
        {
            foreach (var session in _manager.GetSessions())
            {
                var snapshot = await BuildSnapshotAsync(session, ct);
                if (snapshot is not null) result.Add(snapshot);
            }
        }
        catch (Exception ex)
        {
            LogError("enumerate sessions", ex);
        }
        return result;
    }

    public Task<bool> SelectSessionAsync(string sessionId, CancellationToken ct = default)
    {
        if (_manager is null || string.IsNullOrWhiteSpace(sessionId)) return Task.FromResult(false);
        try
        {
            var exists = _manager.GetSessions().Any(s => s.SourceAppUserModelId == sessionId);
            if (!exists) return Task.FromResult(false);
            lock (_lock) _selectedSessionId = sessionId;
            AttachToCurrentSession();
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            LogError("select session", ex);
            return Task.FromResult(false);
        }
    }

    public async Task<bool> PlayAsync(CancellationToken ct = default) => await ExecuteCommandAsync(s => s.TryPlayAsync().AsTask(ct), "play");
    public async Task<bool> PauseAsync(CancellationToken ct = default) => await ExecuteCommandAsync(s => s.TryPauseAsync().AsTask(ct), "pause");
    public async Task<bool> ToggleAsync(CancellationToken ct = default) => await ExecuteCommandAsync(s => s.TryTogglePlayPauseAsync().AsTask(ct), "toggle");
    public async Task<bool> NextAsync(CancellationToken ct = default) => await ExecuteCommandAsync(s => s.TrySkipNextAsync().AsTask(ct), "next");
    public async Task<bool> PreviousAsync(CancellationToken ct = default) => await ExecuteCommandAsync(s => s.TrySkipPreviousAsync().AsTask(ct), "previous");

    public async Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        if (position < TimeSpan.Zero) return false;
        return await ExecuteCommandAsync(s => s.TryChangePlaybackPositionAsync(position.Ticks).AsTask(ct), "seek");
    }

    private async Task<bool> ExecuteCommandAsync(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> command, string operation)
    {
        var session = ResolveSession();
        if (session is null) return false;
        try
        {
            return await command(session);
        }
        catch (Exception ex)
        {
            LogError(operation, ex);
            return false;
        }
    }

    public async Task<byte[]?> GetArtworkAsync(string artworkId, CancellationToken ct = default)
    {
        if (_manager is null || string.IsNullOrWhiteSpace(artworkId)) return null;
        try
        {
            var session = _manager.GetSessions().FirstOrDefault(s => s.SourceAppUserModelId == artworkId);
            if (session is null) return null;
            var props = await session.TryGetMediaPropertiesAsync().AsTask(ct);
            var thumbnail = props.Thumbnail;
            if (thumbnail is null) return null;
            using var stream = await thumbnail.OpenReadAsync().AsTask(ct);
            var size = (int)Math.Min(stream.Size, 5 * 1024 * 1024);
            if (size <= 0) return null;
            using var reader = new global::Windows.Storage.Streams.DataReader(stream);
            await reader.LoadAsync((uint)size).AsTask(ct);
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch (Exception ex)
        {
            LogError("read artwork", ex);
            return null;
        }
    }

    private void AttachToCurrentSession()
    {
        if (_manager is null || _disposed) return;
        var session = ResolveSession();
        if (session is null)
        {
            if (_currentSession is not null)
            {
                DetachSession();
                RaiseSnapshotChanged();
            }
            return;
        }
        if (ReferenceEquals(_currentSession, session))
        {
            RaiseSnapshotChanged();
            return;
        }

        DetachSession();
        _currentSession = session;
        session.MediaPropertiesChanged += OnMediaPropertiesChanged;
        session.PlaybackInfoChanged += OnPlaybackInfoChanged;
        session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        RaiseSnapshotChanged();
    }

    private GlobalSystemMediaTransportControlsSession? ResolveSession()
    {
        if (_manager is null) return null;
        try
        {
            var sessions = _manager.GetSessions();
            string? selected;
            lock (_lock) selected = _selectedSessionId;
            if (!string.IsNullOrWhiteSpace(selected))
            {
                var selectedSession = sessions.FirstOrDefault(s => s.SourceAppUserModelId == selected);
                if (selectedSession is not null) return selectedSession;
                lock (_lock) _selectedSessionId = null;
            }

            var current = _manager.GetCurrentSession();
            if (current is not null && IsPlaying(current)) return current;
            var playing = sessions.FirstOrDefault(IsPlaying);
            if (playing is not null) return playing;
            if (current is not null) return current;
            return sessions.FirstOrDefault(s => s.GetPlaybackInfo().PlaybackStatus ==
                       GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                   ?? sessions.FirstOrDefault()
                   ?? _currentSession;
        }
        catch (Exception ex)
        {
            LogError("resolve session", ex);
            return _currentSession;
        }
    }

    private static bool IsPlaying(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.GetPlaybackInfo().PlaybackStatus ==
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch
        {
            return false;
        }
    }

    private void DetachSession()
    {
        if (_currentSession is null) return;
        _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
        _currentSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        _currentSession = null;
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        AttachToCurrentSession();
        SessionsChanged?.Invoke();
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) =>
        AttachToCurrentSession();

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => RaiseSnapshotChanged();
    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => RaiseSnapshotChanged();
    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => RaiseSnapshotChanged();

    private void RaiseSnapshotChanged()
    {
        if (_disposed || Interlocked.Exchange(ref _snapshotNotificationPending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                // Timeline events can arrive in bursts. Publish one snapshot per burst.
                await Task.Delay(250);
                if (_disposed) return;
                var snapshot = await GetSnapshotAsync();
                SnapshotChanged?.Invoke(snapshot);
            }
            catch (Exception ex)
            {
                LogError("publish snapshot", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _snapshotNotificationPending, 0);
            }
        });
    }

    private async Task<MediaSnapshot?> BuildSnapshotAsync(GlobalSystemMediaTransportControlsSession session, CancellationToken ct)
    {
        global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback = null;
        GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline = null;
        try { props = await session.TryGetMediaPropertiesAsync().AsTask(ct); }
        catch (Exception ex) { LogError("read media properties", ex); }
        try { playback = session.GetPlaybackInfo(); }
        catch (Exception ex) { LogError("read playback info", ex); }
        try { timeline = session.GetTimelineProperties(); }
        catch (Exception ex) { LogError("read timeline", ex); }

        var position = timeline?.Position ?? TimeSpan.Zero;
        var end = timeline?.EndTime ?? TimeSpan.Zero;
        var updatedAt = GetUpdatedAt(session, timeline, playback, position, end);
        var controls = playback?.Controls;
        return new MediaSnapshot
        {
            SessionId = session.SourceAppUserModelId,
            SourceAppId = null,
            ApplicationName = ResolveApplicationName(session),
            Title = props?.Title,
            Artist = props?.Artist,
            Album = props?.AlbumTitle,
            ArtworkId = props?.Thumbnail is null ? null : session.SourceAppUserModelId,
            PlaybackStatus = playback?.PlaybackStatus switch
            {
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => PlaybackStatus.Playing,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => PlaybackStatus.Paused,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => PlaybackStatus.Stopped,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => PlaybackStatus.Closed,
                _ => PlaybackStatus.Unknown
            },
            PositionMs = timeline is null ? null : Math.Max(0, position.Ticks / 10_000),
            DurationMs = end > position && end > TimeSpan.Zero ? (long?)(end.Ticks / 10_000) : null,
            PlaybackRate = playback?.PlaybackRate,
            UpdatedAt = updatedAt,
            Capabilities = new MediaCapabilities
            {
                CanPlay = controls?.IsPlayEnabled == true,
                CanPause = controls?.IsPauseEnabled == true,
                CanToggle = controls?.IsPlayPauseToggleEnabled == true,
                CanGoNext = controls?.IsNextEnabled == true,
                CanGoPrevious = controls?.IsPreviousEnabled == true,
                CanSeek = controls?.IsPlaybackPositionEnabled == true && end > position,
                CanStop = controls?.IsStopEnabled == true,
                CanShuffle = controls?.IsShuffleEnabled == true,
                CanRepeat = controls?.IsRepeatEnabled == true
            }
        };
    }

    private long GetUpdatedAt(
        GlobalSystemMediaTransportControlsSession session,
        GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback,
        TimeSpan position,
        TimeSpan end)
    {
        if (timeline?.LastUpdatedTime is { } timestamp && timestamp != default)
            return timestamp.ToUnixTimeMilliseconds();

        var signature = $"{position.Ticks}:{end.Ticks}:{playback?.PlaybackStatus}:{playback?.PlaybackRate}";
        lock (_lock)
        {
            var sessionId = session.SourceAppUserModelId;
            if (_fallbackTimestamps.TryGetValue(sessionId, out var existing) && existing.Signature == signature)
                return existing.UpdatedAt;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _fallbackTimestamps[sessionId] = new TimelineFallback(signature, now);
            return now;
        }
    }

    private sealed record TimelineFallback(string Signature, long UpdatedAt);

    private static string ResolveApplicationName(GlobalSystemMediaTransportControlsSession session)
    {
        var id = session.SourceAppUserModelId;
        if (string.IsNullOrWhiteSpace(id)) return "Медиаплеер";
        if (id.Contains("CentBrowser", StringComparison.OrdinalIgnoreCase)) return "Cent Browser";
        if (id.Contains("chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
        var name = id.Split('!')[^1];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileNameWithoutExtension(name);
        return name;
    }

    private static void LogError(string operation, Exception ex) =>
        System.Diagnostics.Trace.TraceError($"CovenPad media {operation} failed: {ex.GetType().Name}");

    public void Dispose()
    {
        _disposed = true;
        if (_manager is not null)
        {
            _manager.SessionsChanged -= OnSessionsChanged;
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
        }
        DetachSession();
    }
}
