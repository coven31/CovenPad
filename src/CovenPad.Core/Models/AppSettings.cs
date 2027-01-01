namespace CovenPad.Core.Models;

public sealed class AppSettings
{
    public string ComputerName { get; set; } = Environment.MachineName;
    public string? SelectedNetworkInterfaceId { get; set; }
    public string? SelectedLocalIp { get; set; }
    public int Port { get; set; } = AppInfo.DefaultPort;
    public bool UseHttps { get; set; }
    public string? HttpsCertificateThumbprint { get; set; }
    // HTTPS requires an explicitly configured local certificate.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HttpsConfigured => UseHttps && !string.IsNullOrWhiteSpace(HttpsCertificateThumbprint);
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoStart { get; set; } = false;
    public bool SaveTextHistory { get; set; } = false;
    public int TextHistoryMaxRecords { get; set; } = 200;
    public int TextHistoryRetentionDays { get; set; } = 7;
    public int MaxChunkSizeBytes { get; set; } = 4 * 1024 * 1024;
    public int MaxConcurrentTransfersPerDevice { get; set; } = 2;
    public int TransferHistoryRetentionDays { get; set; } = 0; // 0 keeps history until cleared manually.
    public string ReceivedFilesDirectory { get; set; } = string.Empty;
    public string Theme { get; set; } = "System";
    public string Language { get; set; } = "ru";
}

public sealed class NetworkState
{
    public string InterfaceId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? IPv4Address { get; set; }
    public string? Gateway { get; set; }
    public bool IsPhysicalActive { get; set; }
    public bool IsAvailable { get; set; }
}

public sealed class DeviceInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSeenAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public string? InstallationId { get; set; }
    public string? ClientPlatform { get; set; }
    public DevicePermissions Permissions { get; set; } = new();
    public bool IsTrusted => RevokedAt is null && DeletedAt is null;
    public string DesktopAccessLabel => IsTrusted && Permissions.Has(DevicePermission.DesktopControl)
        ? "Отключить рабочий стол" : "Разрешить рабочий стол";
    public string StatusLabel => IsTrusted ? "Доверено" : "Отозвано";
    public string InstallationShortId => string.IsNullOrWhiteSpace(InstallationId) || InstallationId.Length < 8
        ? "—"
        : InstallationId[..8].ToUpperInvariant();
}

public sealed class PairingRequest
{
    internal int InvalidCodeAttempts { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string VerificationCode { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public string? DeviceName { get; set; }
    public string? Status { get; set; } = "Pending";
    public bool IsExpired => DateTimeOffset.UtcNow > ExpiresAt;
}

/// <summary>A device's request to join, pending owner approval on Windows.</summary>
public enum PairingRequestStatus { Pending, Approving, Approved, Rejected, Completed, Expired }

public sealed class DevicePairingRequest
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string InviteId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string? DeviceId { get; set; }
    public string? InstallationId { get; set; }
    public string? ClientPlatform { get; set; }
    public string ClientToken { get; set; } = Guid.NewGuid().ToString("N");
    public PairingRequestStatus Status { get; set; } = PairingRequestStatus.Pending;
    public DevicePermissions? Permissions { get; set; }
    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddMinutes(5);
    public bool IsExpired => DateTimeOffset.UtcNow > ExpiresAt;
    public string InstallationShortId => string.IsNullOrWhiteSpace(InstallationId) || InstallationId.Length < 8
        ? "—"
        : InstallationId[..8].ToUpperInvariant();
}
