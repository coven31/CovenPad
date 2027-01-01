using CovenPad.Core.Models;

namespace CovenPad.Core.Abstractions;

public interface ISettingsRepository
{
    Task<T?> GetAsync<T>(string key, CancellationToken ct = default);
    Task<string?> GetRawAsync(string key, CancellationToken ct = default);
    Task SetAsync<T>(string key, T value, CancellationToken ct = default);
    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
}

public interface IDeviceRepository
{
    Task<IReadOnlyList<DeviceInfo>> GetAllAsync(CancellationToken ct = default);
    Task<DeviceInfo?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<DeviceInfo> AddAsync(DeviceInfo device, CancellationToken ct = default);
    Task UpdatePermissionsAsync(string id, DevicePermissions permissions, CancellationToken ct = default);
    Task RenameAsync(string id, string displayName, CancellationToken ct = default);
    Task RevokeAsync(string id, CancellationToken ct = default);
    Task RemoveAsync(string id, CancellationToken ct = default);
    Task TouchAsync(string id, CancellationToken ct = default);
}

public interface ITransferRepository
{
    Task<TransferInfo> CreateAsync(TransferInfo transfer, CancellationToken ct = default);
    // Only the detail lookup loads the full chunk map. Lists and summaries use stored progress.
    Task<TransferInfo?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<TransferInfo?> GetSummaryAsync(string id, CancellationToken ct = default);
    Task<bool> HasChunkAsync(string id, int chunkIndex, CancellationToken ct = default);
    Task<long> MarkChunkReceivedAsync(string id, int chunkIndex, CancellationToken ct = default);
    Task SetExpectedHashAsync(string id, string sha256, CancellationToken ct = default);
    Task CompleteAsync(string id, string? storageName, string? sha256, CancellationToken ct = default);
    Task FailAsync(string id, string errorCode, CancellationToken ct = default);
    Task CancelAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<TransferInfo>> GetRecentAsync(int take = 50, CancellationToken ct = default);
    Task<IReadOnlyList<TransferInfo>> GetRecentForDeviceAsync(string deviceId, int take = 100,
        CancellationToken ct = default, TransferDirection? direction = null);
    Task<IReadOnlyList<TransferInfo>> GetActiveAsync(CancellationToken ct = default, string? deviceId = null);
    Task<int> ClearHistoryAsync(string? deviceId = null, TransferDirection? direction = null,
        long? beforeUtcMs = null, CancellationToken ct = default);
}

public interface ITextRepository
{
    Task<TextMessage> AppendAsync(TextMessage message, CancellationToken ct = default);
    Task<TextMessage?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<TextMessage>> GetRecentAsync(int take = 100, CancellationToken ct = default);
    Task<IReadOnlyList<TextMessage>> GetRecentForDeviceAsync(string deviceId, int take = 100, CancellationToken ct = default);
    Task RemoveAsync(string id, CancellationToken ct = default);
    Task ClearAsync(CancellationToken ct = default);
    Task ClearForDeviceAsync(string deviceId, CancellationToken ct = default, TransferDirection? direction = null);
    Task SetPinnedAsync(string id, bool pinned, CancellationToken ct = default);
}

public interface INetworkService
{
    IReadOnlyList<NetworkState> GetAvailableInterfaces();
    NetworkState? GetById(string interfaceId);
    event Action? NetworkChanged;
}

public interface IMediaService
{
    Task<MediaSnapshot?> GetSnapshotAsync(CancellationToken ct = default);
    Task<IReadOnlyList<MediaSnapshot>> GetSessionsAsync(CancellationToken ct = default);
    Task<bool> SelectSessionAsync(string sessionId, CancellationToken ct = default);
    Task<bool> PlayAsync(CancellationToken ct = default);
    Task<bool> PauseAsync(CancellationToken ct = default);
    Task<bool> ToggleAsync(CancellationToken ct = default);
    Task<bool> NextAsync(CancellationToken ct = default);
    Task<bool> PreviousAsync(CancellationToken ct = default);
    Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default);
    Task<byte[]?> GetArtworkAsync(string artworkId, CancellationToken ct = default);
    event Action<MediaSnapshot?>? SnapshotChanged;
    event Action? SessionsChanged;
}

public interface IAudioService
{
    Task<AudioSnapshot> GetSnapshotAsync(CancellationToken ct = default);
    Task SetMasterVolumeAsync(int value, CancellationToken ct = default);
    Task SetMuteAsync(bool muted, CancellationToken ct = default);
    Task<IReadOnlyList<AudioSessionInfo>> GetSessionsAsync(CancellationToken ct = default);
    Task<bool> SetSessionVolumeAsync(string sessionId, int value, CancellationToken ct = default);
    Task<bool> SetSessionMuteAsync(string sessionId, bool muted, CancellationToken ct = default);
    Task<IReadOnlyList<AudioOutputDeviceInfo>> GetOutputDevicesAsync(CancellationToken ct = default);
    event Action<AudioSnapshot>? SnapshotChanged;
    event Action? SessionsChanged;
}

public interface IFileTransferService
{
    Task<TransferInfo> CreateUploadAsync(string deviceId, string fileName, long sizeBytes, string? contentType,
        string? expectedSha256 = null, CancellationToken ct = default);
    Task<TransferInfo> ResumeUploadAsync(string transferId, ResumeUploadRequest request, CancellationToken ct = default);
    Task<TransferInfo> CreateDownloadAsync(string deviceId, string filePath, IProgress<long>? progress = null, CancellationToken ct = default);
    Task<TransferInfo> WriteChunkAsync(string transferId, int chunkIndex, Stream data, CancellationToken ct = default);
    Task<TransferInfo> CompleteAsync(string transferId, string? expectedSha256, CancellationToken ct = default);
    Task CancelAsync(string transferId, CancellationToken ct = default);
    Task<TransferInfo?> GetAsync(string transferId, CancellationToken ct = default);
    Task<Stream?> OpenDownloadAsync(string transferId, CancellationToken ct = default);
    Task<int> ClearHistoryAsync(string? deviceId = null, TransferDirection? direction = null, CancellationToken ct = default);
    Task<int> ClearExpiredHistoryAsync(CancellationToken ct = default);
    event Action<TransferInfo>? TransferChanged;
    event Action<string?>? HistoryCleared;
}

public interface IRemoteDesktopService
{
    IReadOnlyList<DesktopMonitor> GetMonitors();
    DesktopCapture CaptureFrame(int? maxEdge, string? monitor = null, int quality = 75);
    bool SendPointer(DesktopPointer command, string deviceId);
    bool SendKeyboard(DesktopKeyboard command, string deviceId);
    void ReleasePointer(string? deviceId = null);
    event Action? ActivityStarted;
}

public interface ITextExchangeService
{
    Task<TextMessage> SendAsync(string deviceId, string content, CancellationToken ct = default);
    Task<TextMessage> SendToDeviceAsync(string targetDeviceId, string content, CancellationToken ct = default);
    Task<IReadOnlyList<TextMessage>> GetRecentAsync(CancellationToken ct = default);
    Task<IReadOnlyList<TextMessage>> GetRecentForDeviceAsync(string deviceId, CancellationToken ct = default);
    Task<TextMessage?> GetByIdAsync(string messageId, CancellationToken ct = default);
    Task DeleteAsync(TextMessage message, CancellationToken ct = default);
    Task ClearAsync(CancellationToken ct = default);
    Task ClearForDeviceAsync(string deviceId, CancellationToken ct = default, TransferDirection? direction = null);
    event Action<TextMessage>? MessageReceived;
    event Action<string?>? MessagesRemoved;
}

public interface IPairingService
{
    // Invites (created by the Windows owner, shown as QR in WPF)
    Task<PairingRequest> CreateInviteAsync(CancellationToken ct = default);
    Task<PairingRequest?> GetInviteAsync(string id, CancellationToken ct = default);
    Task CancelInviteAsync(string inviteId, CancellationToken ct = default);

    // Device pairing requests (submitted by the mobile client, approved on Windows)
    Task<DevicePairingRequest> CreatePairingRequestAsync(string inviteId, string deviceName, string? verificationCode = null, CancellationToken ct = default, string? installationId = null, string? clientPlatform = null);
    Task<DevicePairingRequest?> GetPairingRequestAsync(string requestId, CancellationToken ct = default);
    Task<IReadOnlyList<DevicePairingRequest>> GetPendingRequestsAsync(CancellationToken ct = default);
    Task<DeviceInfo?> ApproveRequestAsync(string requestId, DevicePermissions permissions, CancellationToken ct = default);
    Task RejectRequestAsync(string requestId, CancellationToken ct = default);
    Task<DeviceInfo?> CompletePairingAsync(string requestId, CancellationToken ct = default);

    Task RevokeAsync(string deviceId, CancellationToken ct = default);
    Task DeleteAsync(string deviceId, CancellationToken ct = default);
    Task SetDesktopAccessAsync(string deviceId, bool enabled, CancellationToken ct = default);
    Task SetKeyboardAccessAsync(string deviceId, bool enabled, CancellationToken ct = default);

    // Safe, owner-visible diagnostics. Messages must not contain invite/request IDs or secrets.
    IReadOnlyList<string> GetDiagnosticLog();
    void WriteDiagnostic(string message);

    event Action<DevicePairingRequest>? RequestPending;
    event Action<DeviceInfo>? DeviceAdded;
    event Action<string>? DeviceRevoked;
    event Action<string>? PermissionsChanged;
    event Action? DiagnosticsChanged;
}

public interface ITimerService
{
    Task<TimerInfo> StartAsync(TimeSpan duration, TimerActionType action, int fadeSeconds = 0, CancellationToken ct = default);
    Task ExtendAsync(TimeSpan by, CancellationToken ct = default);
    Task CancelAsync(CancellationToken ct = default);
    Task<TimerInfo?> GetAsync(CancellationToken ct = default);
    event Action<TimerInfo?>? TimerChanged;
}

public interface ICapabilityService
{
    Task<CapabilityState> GetCapabilitiesAsync(CancellationToken ct = default);
    event Action? CapabilitiesChanged;
}

public interface INotificationService
{
    void ShowNotification(string title, string message);
}
