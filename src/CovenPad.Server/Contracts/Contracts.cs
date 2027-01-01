using CovenPad.Core.Models;

namespace CovenPad.Server.Contracts;

public sealed record CreateTransferRequest(string FileName, long SizeBytes, string? ContentType, long? LastModified, string? Sha256);
public sealed record ChunkUploadResult(bool Accepted, long ReceivedBytes, double Percent);
public sealed record CompleteTransferRequest(string? Sha256);
public sealed record SendTextRequest(string Content, string? DeviceId);
public sealed record CreateTimerRequest(int Minutes, string Action, int? FadeSeconds);
public sealed record ExtendTimerRequest(int Minutes);
public sealed record MediaSeekRequest(long PositionMs);
public sealed record VolumeRequest(int Value);
public sealed record MuteRequest(bool Muted);
public sealed record SessionVolumeRequest(int Value);
public sealed record SessionMuteRequest(bool Muted);
public sealed record ConfirmPairingRequest(string InviteId, string DeviceName, List<string> Permissions);
public sealed record PairingRequestSubmitRequest(string InviteId, string DeviceName, string? VerificationCode, string? InstallationId);
public sealed record PairingCompleteRequest(string RequestId);
public sealed record UpdatePermissionsRequest(List<string> Permissions);
public sealed record PairingInviteResponse(string InviteId, string VerificationCode, long ExpiresAt);

public static class ContractMapper
{
    public static DevicePermissions MapPermissions(IEnumerable<string> names)
    {
        var result = new DevicePermissions();
        foreach (var n in names)
        {
            if (Enum.TryParse<DevicePermission>(n, ignoreCase: true, out var p) && Enum.IsDefined(p)
                && string.Equals(p.ToString(), n, StringComparison.OrdinalIgnoreCase)) result.Grant(p);
        }
        return result;
    }

    public static IEnumerable<string> MapPermissions(DevicePermissions perms) => perms.Granted.Select(p => p.ToString());
}
