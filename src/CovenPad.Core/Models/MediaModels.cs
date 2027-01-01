namespace CovenPad.Core.Models;

public enum PlaybackStatus
{
    Unknown,
    Playing,
    Paused,
    Stopped,
    Closed
}

public sealed class MediaCapabilities
{
    public bool CanPlay { get; set; }
    public bool CanPause { get; set; }
    public bool CanToggle { get; set; }
    public bool CanGoNext { get; set; }
    public bool CanGoPrevious { get; set; }
    public bool CanSeek { get; set; }
    public bool CanStop { get; set; }
    public bool CanShuffle { get; set; }
    public bool CanRepeat { get; set; }
}

public sealed class MediaSnapshot
{
    public string? SessionId { get; set; }
    public string? SourceAppId { get; set; }
    public string? ApplicationName { get; set; }
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public string? ArtworkId { get; set; }
    public PlaybackStatus PlaybackStatus { get; set; } = PlaybackStatus.Unknown;
    public long? PositionMs { get; set; }
    public long? DurationMs { get; set; }
    public double? PlaybackRate { get; set; }
    public long UpdatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public MediaCapabilities Capabilities { get; set; } = new();
    public bool IsLive => DurationMs is null or 0;
}

public sealed class AudioSnapshot
{
    public int MasterVolume { get; set; }
    public bool Muted { get; set; }
    public string? OutputDeviceId { get; set; }
    public string? OutputDeviceName { get; set; }
    public long UpdatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public sealed class AudioSessionInfo
{
    public string SessionId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? ProcessName { get; set; }
    public int Volume { get; set; }
    public bool Muted { get; set; }
    public bool Active { get; set; }
}

public sealed class AudioOutputDeviceInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
}
