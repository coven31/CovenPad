using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Services;
using CovenPad.Infrastructure.Storage;

namespace CovenPad.Infrastructure.Tests;

/// <summary>
/// Integration tests for the owner-confirmed pairing & authorization lifecycle,
/// using a real isolated SQLite database (no production data).
/// </summary>
public class PairingLifecycleTests : IDisposable
{
    private readonly TemporaryDatabase _database = new();
    private readonly DeviceRepository _devices;
    private readonly PairingService _pairing;

    public PairingLifecycleTests()
    {
        DatabaseInitializer.Initialize(_database.Factory);
        _devices = new DeviceRepository(_database.Factory);
        _pairing = new PairingService(_devices);
    }

    [Fact]
    public async Task FullPairingLifecycle_CreatesTrustedDevice()
    {
        // 1. Owner creates an invite.
        var invite = await _pairing.CreateInviteAsync();
        Assert.NotNull(invite.VerificationCode);

        // 2. Mobile client submits a pairing request (no session yet).
        var request = await _pairing.CreatePairingRequestAsync(invite.Id, "Test iPhone", invite.VerificationCode);
        Assert.Equal(PairingRequestStatus.Pending, request.Status);

        // 3. Not yet trusted -> no device exists.
        Assert.Empty(await _devices.GetAllAsync());

        // 4. Owner approves with permissions.
        var perms = new DevicePermissions();
        perms.Grant(DevicePermission.MediaRead);
        perms.Grant(DevicePermission.FileSend);
        var device = await _pairing.ApproveRequestAsync(request.Id, perms);
        Assert.NotNull(device);
        Assert.True(device!.IsTrusted);
        Assert.True(device.Permissions.Has(DevicePermission.FileSend));

        // 5. Mobile completes pairing -> gets the device (session would be issued).
        var completed = await _pairing.CompletePairingAsync(request.Id);
        Assert.NotNull(completed);
        Assert.Equal(device.Id, completed!.Id);

        // 6. Request cannot be completed twice.
        Assert.Null(await _pairing.CompletePairingAsync(request.Id));
    }

    [Fact]
    public async Task PairingRequest_PersistsInstallationMetadata()
    {
        var invite = await _pairing.CreateInviteAsync();
        var installationId = Guid.NewGuid().ToString("N");
        var request = await _pairing.CreatePairingRequestAsync(
            invite.Id, "Test iPhone", invite.VerificationCode,
            installationId: installationId, clientPlatform: "iPhone · Safari");

        var device = await _pairing.ApproveRequestAsync(request.Id, new DevicePermissions());

        Assert.NotNull(device);
        Assert.Equal(installationId, device!.InstallationId);
        Assert.Equal("iPhone · Safari", device.ClientPlatform);
        var stored = await _devices.GetByIdAsync(device.Id);
        Assert.Equal(installationId, stored!.InstallationId);
        Assert.Equal("iPhone · Safari", stored.ClientPlatform);
    }

    [Fact]
    public async Task RequestWithoutApproval_CannotComplete()
    {
        var invite = await _pairing.CreateInviteAsync();
        var request = await _pairing.CreatePairingRequestAsync(invite.Id, "Test iPhone", invite.VerificationCode);
        // Still pending -> complete must fail.
        Assert.Null(await _pairing.CompletePairingAsync(request.Id));
    }

    [Fact]
    public async Task Revoke_MakesDeviceUntrusted()
    {
        var invite = await _pairing.CreateInviteAsync();
        var request = await _pairing.CreatePairingRequestAsync(invite.Id, "Test iPhone", invite.VerificationCode);
        var perms = new DevicePermissions();
        perms.Grant(DevicePermission.AudioRead);
        var device = await _pairing.ApproveRequestAsync(request.Id, perms);
        Assert.NotNull(device);

        await _pairing.RevokeAsync(device!.Id);
        var after = await _devices.GetByIdAsync(device.Id);
        Assert.False(after!.IsTrusted);
        Assert.NotNull(after.RevokedAt);
    }

    [Fact]
    public async Task Delete_RevokesAndHidesRecordWithoutDeletingIt()
    {
        var invite = await _pairing.CreateInviteAsync();
        var request = await _pairing.CreatePairingRequestAsync(invite.Id, "Test iPhone", invite.VerificationCode);
        var device = await _pairing.ApproveRequestAsync(request.Id, new DevicePermissions());
        Assert.NotNull(device);

        await _pairing.DeleteAsync(device!.Id);

        Assert.Empty(await _devices.GetAllAsync());
        var stored = await _devices.GetByIdAsync(device.Id);
        Assert.NotNull(stored);
        Assert.False(stored!.IsTrusted);
        Assert.NotNull(stored.DeletedAt);
    }

    [Fact]
    public async Task PendingRequest_IsSharedAndCanBeRejected()
    {
        var invite = await _pairing.CreateInviteAsync();
        DevicePairingRequest? observed = null;
        _pairing.RequestPending += request => observed = request;

        var request = await _pairing.CreatePairingRequestAsync(invite.Id, "Test iPhone", invite.VerificationCode);

        Assert.Same(request, observed);
        Assert.Contains(await _pairing.GetPendingRequestsAsync(), r => r.Id == request.Id);
        await _pairing.RejectRequestAsync(request.Id);
        Assert.Empty(await _pairing.GetPendingRequestsAsync());
        Assert.Null(await _pairing.CompletePairingAsync(request.Id));
    }

    [Fact]
    public async Task ExpiredPendingRequest_TransitionsToExpired()
    {
        var invite = await _pairing.CreateInviteAsync();
        var request = await _pairing.CreatePairingRequestAsync(invite.Id, "Test iPhone", invite.VerificationCode);
        request.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);

        var fetched = await _pairing.GetPairingRequestAsync(request.Id);

        Assert.NotNull(fetched);
        Assert.Equal(PairingRequestStatus.Expired, fetched!.Status);
        Assert.Empty(await _pairing.GetPendingRequestsAsync());
    }

    [Fact]
    public async Task VerificationCode_IsRequired_AndInviteIsSingleUse()
    {
        var invite = await _pairing.CreateInviteAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pairing.CreatePairingRequestAsync(invite.Id, "Test iPhone", "wrong-code"));

        var request = await _pairing.CreatePairingRequestAsync(invite.Id, "Test iPhone", invite.VerificationCode);
        Assert.Equal(PairingRequestStatus.Pending, request.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pairing.CreatePairingRequestAsync(invite.Id, "Test iPhone", invite.VerificationCode));
        Assert.Single(await _pairing.GetPendingRequestsAsync());
    }

    [Fact]
    public async Task RepeatedInvalidCodes_BlockOnlyTheCurrentInvite()
    {
        var invite = await _pairing.CreateInviteAsync();
        for (var i = 0; i < 5; i++)
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _pairing.CreatePairingRequestAsync(invite.Id, "phone", "000000"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pairing.CreatePairingRequestAsync(invite.Id, "phone", invite.VerificationCode));
        var fresh = await _pairing.CreateInviteAsync();
        var accepted = await _pairing.CreatePairingRequestAsync(fresh.Id, "phone", fresh.VerificationCode);
        Assert.Equal(PairingRequestStatus.Pending, accepted.Status);
    }

    [Fact]
    public async Task InvalidInvite_Rejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _pairing.CreatePairingRequestAsync("nonexistent-invite", "Test"));
    }

    public void Dispose() => _database.Dispose();
}
