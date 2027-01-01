using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;

namespace CovenPad.Core.Services;

public sealed class CapabilityService : ICapabilityService
{
    private readonly IMediaService? _media;
    private readonly IAudioService? _audio;
    private readonly IFileTransferService _files;

    public event Action? CapabilitiesChanged;

    public CapabilityService(IMediaService? media, IAudioService? audio, IFileTransferService files)
    {
        _media = media;
        _audio = audio;
        _files = files;
        if (_media is not null)
        {
            _media.SnapshotChanged += _ => OnChanged();
            _media.SessionsChanged += OnChanged;
        }
        if (_audio is not null)
        {
            _audio.SnapshotChanged += _ => OnChanged();
            _audio.SessionsChanged += OnChanged;
        }
    }

    private void OnChanged() => CapabilitiesChanged?.Invoke();

    public Task<CapabilityState> GetCapabilitiesAsync(CancellationToken ct = default)
    {
        var state = new CapabilityState
        {
            Media = _media is null
                ? new FeatureAvailability { Available = false, Reason = "Сервис медиа недоступен" }
                : new FeatureAvailability { Available = true },
            Audio = _audio is null
                ? new FeatureAvailability { Available = false, Reason = "Аудиоустройство недоступно" }
                : new FeatureAvailability { Available = true },
            Files = _files is null
                ? new FeatureAvailability { Available = false, Reason = "Сервис файлов недоступен" }
                : new FeatureAvailability { Available = true },
            BluetoothReceiver = new FeatureAvailability { Available = false, Reason = "Требуется поддержка AudioPlaybackConnection и Bluetooth" },
            // The server determines desktop availability for each authenticated device and connection.
        };
        return Task.FromResult(state);
    }
}

public sealed class PermissionService
{
    public static bool Can(DeviceInfo? device, DevicePermission permission) =>
        device is not null && device.IsTrusted && device.Permissions.Has(permission);

    public static IReadOnlyList<DevicePermission> AllPermissions => Enum.GetValues<DevicePermission>();
}
