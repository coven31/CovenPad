using CovenPad.Core.Abstractions;
using CovenPad.Server.Auth;
using Microsoft.AspNetCore.SignalR;

namespace CovenPad.Server.Hubs;

/// <summary>SignalR hub for permission-filtered, device-specific state events.</summary>
public sealed class StateHub : Hub
{
    private readonly IDeviceRepository? _devices;

    public StateHub(IDeviceRepository? devices = null) => _devices = devices;

    public static string DeviceGroup(string deviceId) => $"device:{deviceId}";

    public override async Task OnConnectedAsync()
    {
        var deviceId = CovenPadAuth.GetDeviceId(Context.User);
        var device = deviceId is null || _devices is null
            ? null
            : await _devices.GetByIdAsync(deviceId, Context.ConnectionAborted);
        if (device is null || !device.IsTrusted)
        {
            Context.Abort();
            return;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, DeviceGroup(device.Id), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception) => base.OnDisconnectedAsync(exception);
}

/// <summary>Revisioned state event envelope pushed to clients.</summary>
public sealed class StateEvent
{
    public long Revision { get; set; }
    public long Timestamp { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public required string Type { get; set; }
    public object? Data { get; set; }
}

/// <summary>Monotonic revision generator for state events.</summary>
public sealed class StateRevisionCounter
{
    private long _revision;
    public long Next() => Interlocked.Increment(ref _revision);
    public long Current => Interlocked.Read(ref _revision);
}
