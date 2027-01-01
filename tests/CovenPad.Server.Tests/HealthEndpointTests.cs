using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Server;
using CovenPad.Server.Hubs;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using System.Net;
using System.Net.Http.Json;

namespace CovenPad.Server.Tests;

public sealed class HealthEndpointTests : IAsyncLifetime
{
    private readonly ServiceProvider _provider;
    private readonly CovenPadServer _server;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("covenpad_health_");
    private readonly HttpClient _client = new(new HttpClientHandler { UseProxy = false });

    public HealthEndpointTests()
    {
        // Mock platform services (platform-independent test host).
        var devices = Substitute.For<IDeviceRepository>();
        devices.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((DeviceInfo?)null);
        devices.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<DeviceInfo>());

        var caps = Substitute.For<ICapabilityService>();
        caps.GetCapabilitiesAsync(Arg.Any<CancellationToken>()).Returns(new CapabilityState());

        var services = new ServiceCollection();
        services.AddSingleton<StateRevisionCounter>();
        services.AddSingleton(devices);
        services.AddSingleton(caps);
        services.AddLogging();
        _provider = services.BuildServiceProvider();

        _server = new CovenPadServer(_provider);
    }

    public async Task InitializeAsync()
    {
        var options = LocalOptions();
        await _server.StartAsync(options);
        _client.BaseAddress = new Uri($"http://127.0.0.1:{options.Port}");
    }

    private ServerOptions LocalOptions() => new()
    {
        LocalIp = "127.0.0.1",
        Port = 0,
        WebRootPath = _root.CreateSubdirectory("web").FullName,
        DataProtectionKeysPath = _root.CreateSubdirectory("keys").FullName
    };

    [Fact]
    public void FreshProfileAndServerAgreeOnThePublishedDefaults()
    {
        var defaults = new ServerOptions();
        Assert.Equal("CovenPad", defaults.ApplicationName);
        Assert.Equal(47892, defaults.Port);
        Assert.Equal(defaults.Port, new AppSettings().Port);
    }

    [Fact]
    public async Task Health_ReturnsReady()
    {
        var response = await _client.GetAsync("/health");
        Assert.True(response.IsSuccessStatusCode);
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.Equal("CovenPad", body!["application"]);
        Assert.Equal(CovenPad.Core.AppInfo.Version, body["version"]);
        Assert.Equal("ready", body["status"]);
    }

    [Fact]
    public async Task Me_WithoutSession_Returns401()
    {
        var response = await _client.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Capabilities_WithoutSession_Returns401()
    {
        var response = await _client.GetAsync("/api/v1/capabilities");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ParallelLoopbackServers_BecomeReadyOnDistinctAssignedPorts()
    {
        Assert.Equal(ServerState.Ready, _server.GetState());
        var options = LocalOptions();
        await using var second = new CovenPadServer(_provider);
        await second.StartAsync(options);
        Assert.Equal(ServerState.Ready, second.GetState());
        Assert.InRange(options.Port, 1, 65535);
        Assert.NotEqual(_client.BaseAddress!.Port, options.Port);
        using var response = await _client.GetAsync($"http://127.0.0.1:{options.Port}/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _server.DisposeAsync();
        await _provider.DisposeAsync();
        _root.Delete(recursive: true);
    }
}
