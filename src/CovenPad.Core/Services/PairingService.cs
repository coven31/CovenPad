using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using System.Security.Cryptography;

namespace CovenPad.Core.Services;

/// <summary>
/// Owner-confirmed pairing flow. Invites and requests live in this singleton service;
/// Kestrel and WPF receive the same instance through dependency injection.
/// </summary>
public sealed class PairingService : IPairingService
{
    private readonly IDeviceRepository _devices;
    private readonly Dictionary<string, PairingRequest> _invites = new();
    private readonly Dictionary<string, DevicePairingRequest> _requests = new();
    private readonly List<string> _diagnostics = new();
    private readonly object _lock = new();
    private readonly SemaphoreSlim _permissionUpdates = new(1, 1);

    public event Action<DevicePairingRequest>? RequestPending;
    public event Action<DeviceInfo>? DeviceAdded;
    public event Action<string>? DeviceRevoked;
    public event Action<string>? PermissionsChanged;
    public event Action? DiagnosticsChanged;

    public PairingService(IDeviceRepository devices) => _devices = devices;

    private static string? NormalizeInstallationId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Guid.TryParseExact(value.Trim(), "N", out var id) ? id.ToString("N") : null;
    }

    private static string? NormalizeClientPlatform(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        return value.Length > 80 ? value[..80] : value;
    }

    public Task<PairingRequest> CreateInviteAsync(CancellationToken ct = default)
    {
        var invite = new PairingRequest
        {
            VerificationCode = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(),
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(120),
            Status = "Pending"
        };
        lock (_lock)
        {
            foreach (var old in _invites.Values.Where(i => i.IsExpired).ToArray()) _invites.Remove(old.Id);
            foreach (var old in _requests.Values.Where(r => r.IsExpired && r.Status != PairingRequestStatus.Approving).ToArray())
                _requests.Remove(old.Id);
            _invites[invite.Id] = invite;
        }
        WriteDiagnostic("Создано приглашение для сопряжения");
        return Task.FromResult(invite);
    }

    public Task<PairingRequest?> GetInviteAsync(string id, CancellationToken ct = default)
    {
        lock (_lock) return Task.FromResult(_invites.TryGetValue(id, out var invite) ? invite : null);
    }

    public Task CancelInviteAsync(string inviteId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_invites.TryGetValue(inviteId, out var invite)) invite.Status = "Cancelled";
            _invites.Remove(inviteId);
        }
        return Task.CompletedTask;
    }

    public Task<DevicePairingRequest> CreatePairingRequestAsync(string inviteId, string deviceName, string? verificationCode = null, CancellationToken ct = default, string? installationId = null, string? clientPlatform = null)
    {
        DevicePairingRequest request;
        lock (_lock)
        {
            if (!_invites.TryGetValue(inviteId, out var invite) || invite.IsExpired || invite.Status != "Pending")
                throw new InvalidOperationException("Приглашение недействительно или истекло");
            if (string.IsNullOrWhiteSpace(verificationCode)
                || !string.Equals(invite.VerificationCode, verificationCode.Trim(), StringComparison.Ordinal))
            {
                if (++invite.InvalidCodeAttempts >= 5)
                {
                    invite.Status = "Blocked";
                    throw new InvalidOperationException("Слишком много неверных кодов. Создайте новое приглашение на компьютере.");
                }
                throw new InvalidOperationException("Неверный код. Проверьте код на экране компьютера.");
            }
            if (string.IsNullOrWhiteSpace(deviceName)) deviceName = "iPhone";
            deviceName = deviceName.Trim();
            if (deviceName.Length > 100) deviceName = deviceName[..100];

            request = new DevicePairingRequest
            {
                InviteId = inviteId,
                DeviceName = deviceName,
                InstallationId = NormalizeInstallationId(installationId),
                ClientPlatform = NormalizeClientPlatform(clientPlatform),
                Status = PairingRequestStatus.Pending,
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
            };
            _requests[request.Id] = request;
            invite.Status = "InUse";
        }

        WriteDiagnostic("Получена заявка на сопряжение");
        WriteDiagnostic("Заявка имеет статус Pending");
        RequestPending?.Invoke(request);
        return Task.FromResult(request);
    }

    public Task<DevicePairingRequest?> GetPairingRequestAsync(string requestId, CancellationToken ct = default)
    {
        DevicePairingRequest? request;
        var expired = false;
        lock (_lock)
        {
            if (!_requests.TryGetValue(requestId, out request)) return Task.FromResult<DevicePairingRequest?>(null);
            if ((request.Status is PairingRequestStatus.Pending or PairingRequestStatus.Approved) && request.IsExpired)
            {
                request.Status = PairingRequestStatus.Expired;
                expired = true;
            }
        }
        if (expired) WriteDiagnostic("Заявка истекла");
        return Task.FromResult<DevicePairingRequest?>(request);
    }

    public Task<IReadOnlyList<DevicePairingRequest>> GetPendingRequestsAsync(CancellationToken ct = default)
    {
        var pending = new List<DevicePairingRequest>();
        var expired = false;
        lock (_lock)
        {
            foreach (var request in _requests.Values)
            {
                if (request.Status != PairingRequestStatus.Pending) continue;
                if (request.IsExpired)
                {
                    request.Status = PairingRequestStatus.Expired;
                    expired = true;
                }
                else pending.Add(request);
            }
        }
        if (expired) WriteDiagnostic("Заявка истекла");
        return Task.FromResult<IReadOnlyList<DevicePairingRequest>>(pending);
    }

    public async Task<DeviceInfo?> ApproveRequestAsync(string requestId, DevicePermissions permissions, CancellationToken ct = default)
    {
        if (!permissions.HasValidDesktopPermissions)
            throw new InvalidOperationException("Для клавиатуры нужен доступ к рабочему столу");
        DevicePairingRequest request;
        var expired = false;
        lock (_lock)
        {
            if (!_requests.TryGetValue(requestId, out request!)) return null;
            if (request.Status == PairingRequestStatus.Pending && request.IsExpired)
            {
                request.Status = PairingRequestStatus.Expired;
                expired = true;
            }
            else
            {
                if (request.Status != PairingRequestStatus.Pending) return null;
                request.Status = PairingRequestStatus.Approving;
                request.Permissions = permissions;
            }
        }
        if (expired)
        {
            WriteDiagnostic("Заявка истекла");
            return null;
        }

        var device = new DeviceInfo
        {
            DisplayName = request.DeviceName,
            InstallationId = request.InstallationId,
            ClientPlatform = request.ClientPlatform,
            Permissions = permissions
        };
        try
        {
            await _devices.AddAsync(device, ct);
        }
        catch
        {
            lock (_lock)
                request.Status = request.IsExpired ? PairingRequestStatus.Expired : PairingRequestStatus.Pending;
            WriteDiagnostic("Ошибка сохранения подтверждённого устройства");
            throw;
        }

        var expiredAfterSave = false;
        lock (_lock)
        {
            request.DeviceId = device.Id;
            if (request.IsExpired)
            {
                request.Status = PairingRequestStatus.Expired;
                expiredAfterSave = true;
            }
            else
            {
                request.Status = PairingRequestStatus.Approved;
                if (_invites.TryGetValue(request.InviteId, out var invite)) invite.Status = "Confirmed";
            }
        }
        if (expiredAfterSave)
        {
            await _devices.RevokeAsync(device.Id, ct);
            WriteDiagnostic("Заявка истекла во время подтверждения");
            return null;
        }
        WriteDiagnostic("Заявка подтверждена владельцем");
        DeviceAdded?.Invoke(device);
        return device;
    }

    public Task RejectRequestAsync(string requestId, CancellationToken ct = default)
    {
        var rejected = false;
        var expired = false;
        lock (_lock)
        {
            if (_requests.TryGetValue(requestId, out var request) && request.Status == PairingRequestStatus.Pending)
            {
                if (request.IsExpired)
                {
                    request.Status = PairingRequestStatus.Expired;
                    expired = true;
                }
                else
                {
                    request.Status = PairingRequestStatus.Rejected;
                    rejected = true;
                }
            }
        }
        if (rejected) WriteDiagnostic("Заявка отклонена владельцем");
        if (expired) WriteDiagnostic("Заявка истекла");
        return Task.CompletedTask;
    }

    /// <summary>Called by the mobile client after owner approval to finalize and get its session.</summary>
    public async Task<DeviceInfo?> CompletePairingAsync(string requestId, CancellationToken ct = default)
    {
        DevicePairingRequest request;
        lock (_lock)
        {
            if (!_requests.TryGetValue(requestId, out request!)) return null;
            if ((request.Status is PairingRequestStatus.Pending or PairingRequestStatus.Approved) && request.IsExpired)
                request.Status = PairingRequestStatus.Expired;
            if (request.Status != PairingRequestStatus.Approved || request.IsExpired || request.DeviceId is null)
                return null;
            request.Status = PairingRequestStatus.Completed;
        }

        var device = await _devices.GetByIdAsync(request.DeviceId, ct);
        if (device is null || !device.IsTrusted) return null;
        WriteDiagnostic("Заявка завершена; ожидалась выдача сессии");
        return device;
    }

    public async Task RevokeAsync(string deviceId, CancellationToken ct = default)
    {
        await _devices.RevokeAsync(deviceId, ct);
        WriteDiagnostic("Доверие устройства отозвано");
        DeviceRevoked?.Invoke(deviceId);
    }

    public Task SetDesktopAccessAsync(string deviceId, bool enabled, CancellationToken ct = default) =>
        SetPermissionAsync(deviceId, DevicePermission.DesktopControl, enabled, ct);

    public Task SetKeyboardAccessAsync(string deviceId, bool enabled, CancellationToken ct = default) =>
        SetPermissionAsync(deviceId, DevicePermission.DesktopKeyboard, enabled, ct);

    private async Task SetPermissionAsync(string deviceId, DevicePermission permission, bool enabled, CancellationToken ct)
    {
        // Both toggles update the same JSON column. Read the current grants inside the critical section.
        await _permissionUpdates.WaitAsync(ct);
        try
        {
            var device = await _devices.GetByIdAsync(deviceId, ct);
            if (device is null || !device.IsTrusted) throw new InvalidOperationException("Устройство не доверено");
            var permissions = new DevicePermissions();
            permissions.Granted.UnionWith(device.Permissions.Granted);
            if (enabled) permissions.Grant(permission);
            else permissions.Revoke(permission);
            if (!permissions.HasValidDesktopPermissions)
                throw new InvalidOperationException("Для клавиатуры нужен доступ к рабочему столу");
            await _devices.UpdatePermissionsAsync(device.Id, permissions, ct);
        }
        finally { _permissionUpdates.Release(); }
        PermissionsChanged?.Invoke(deviceId);
        WriteDiagnostic(permission == DevicePermission.DesktopKeyboard
            ? enabled ? "Разрешён ввод с клавиатуры" : "Отключён ввод с клавиатуры"
            : enabled ? "Разрешён доступ к рабочему столу" : "Отключён доступ к рабочему столу");
    }

    public async Task DeleteAsync(string deviceId, CancellationToken ct = default)
    {
        // Revoke first so active SignalR connections are terminated. RemoveAsync is a
        // soft delete: transfer history and received files must remain untouched.
        await RevokeAsync(deviceId, ct);
        await _devices.RemoveAsync(deviceId, ct);
        WriteDiagnostic("Запись устройства скрыта владельцем");
    }

    public IReadOnlyList<string> GetDiagnosticLog()
    {
        lock (_lock) return _diagnostics.ToArray();
    }

    public void WriteDiagnostic(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        lock (_lock)
        {
            _diagnostics.Add($"{DateTimeOffset.Now:HH:mm:ss} {message}");
            if (_diagnostics.Count > 200) _diagnostics.RemoveRange(0, _diagnostics.Count - 200);
        }
        DiagnosticsChanged?.Invoke();
    }
}
