using System.Net.NetworkInformation;
using System.Net.Sockets;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;

namespace CovenPad.Infrastructure.Windows;

public sealed class WindowsNetworkService : INetworkService, IDisposable
{
    private readonly List<NetworkState> _interfaces = new();
    private readonly object _lock = new();
    private bool _disposed;

    public event Action? NetworkChanged;

    public WindowsNetworkService()
    {
        Refresh();
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
    }

    public IReadOnlyList<NetworkState> GetAvailableInterfaces()
    {
        lock (_lock) return _interfaces.ToList();
    }

    public NetworkState? GetById(string interfaceId)
    {
        lock (_lock) return _interfaces.FirstOrDefault(i => i.InterfaceId == interfaceId);
    }

    public void Refresh()
    {
        var result = new List<NetworkState>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (ni.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
                && ni.NetworkInterfaceType != NetworkInterfaceType.Unknown) continue;

            var ipv4 = ni.GetIPProperties().UnicastAddresses
                .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 is null) continue;
            var ip = ipv4.Address.ToString();
            if (ip.StartsWith("169.254.")) continue;

            var gateway = ni.GetIPProperties().GatewayAddresses.FirstOrDefault()?.Address.ToString();
            result.Add(new NetworkState
            {
                InterfaceId = ni.Id,
                Name = ni.Name,
                Description = ni.Description,
                IPv4Address = ip,
                Gateway = gateway,
                IsPhysicalActive = true,
                IsAvailable = true
            });
        }
        lock (_lock)
        {
            _interfaces.Clear();
            _interfaces.AddRange(result);
        }
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Refresh();
        NetworkChanged?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
    }
}
