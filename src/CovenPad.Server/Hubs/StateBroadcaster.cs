using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace CovenPad.Server.Hubs;

/// <summary>
/// Publishes revisioned notifications to device groups. Private payloads are never
/// sent through the hub; clients fetch the permitted snapshot through the API.
/// </summary>
public sealed class StateBroadcaster
{
    private readonly StateRevisionCounter _revision;
    private readonly IDeviceRepository? _devices;
    private readonly ILogger<StateBroadcaster>? _logger;
    private IHubContext<StateHub>? _hub;

    public StateBroadcaster(
        StateRevisionCounter revision,
        IDeviceRepository? devices = null,
        ILogger<StateBroadcaster>? logger = null)
    {
        _revision = revision;
        _devices = devices;
        _logger = logger;
    }

    public void SetHub(IHubContext<StateHub>? hub) => _hub = hub;

    public void Publish(string type, object? data = null, string? deviceId = null)
    {
        if (_hub is null) return;
        _ = PublishCoreAsync(type, data, deviceId);
    }

    private async Task PublishCoreAsync(string type, object? data, string? deviceId)
    {
        try
        {
            var hub = _hub;
            if (hub is null) return;
            var evt = new StateEvent { Revision = _revision.Next(), Type = type, Data = type is "TextReceived" or "TextRemoved" ? null : data };

            if (deviceId is not null)
            {
                var group = StateHub.DeviceGroup(deviceId);
                if (type == "ConnectionTerminated")
                {
                    await hub.Clients.Group(group).SendAsync("state", evt);
                    await hub.Clients.Group(group).SendAsync("terminate", new { });
                    return;
                }

                var target = _devices is null ? null : await _devices.GetByIdAsync(deviceId);
                if (target is null || !target.IsTrusted || !CanReceive(target, type)) return;
                await hub.Clients.Group(group).SendAsync("state", evt);
                return;
            }

            if (_devices is null) return;
            var devices = await _devices.GetAllAsync();
            foreach (var device in devices)
            {
                if (!device.IsTrusted || !CanReceive(device, type)) continue;
                await hub.Clients.Group(StateHub.DeviceGroup(device.Id)).SendAsync("state", evt);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to publish SignalR event {EventType}", type);
        }
    }

    private static bool CanReceive(DeviceInfo device, string type)
    {
        var permissions = device.Permissions;
        return type switch
        {
            "MediaChanged" or "MediaSessionsChanged" => permissions.Has(DevicePermission.MediaRead),
            "AudioChanged" or "AudioSessionsChanged" => permissions.Has(DevicePermission.AudioRead),
            "TextReceived" or "TextRemoved" =>
                permissions.Has(DevicePermission.TextReceive) || permissions.Has(DevicePermission.TextSend),
            "TransferCreated" or "TransferProgress" or "TransferCompleted" or "TransferFailed" or "TransferCancelled" or "TransferHistoryCleared" =>
                permissions.Has(DevicePermission.FileSend) || permissions.Has(DevicePermission.FileReceive),
            "TimerChanged" => permissions.Has(DevicePermission.TimerControl),
            "PermissionsChanged" or "ConnectionTerminated" => true,
            _ => false
        };
    }
}
