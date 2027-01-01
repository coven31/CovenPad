using System.Net;
using System.Text;
using System.Text.Json;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Services;
using CovenPad.Server;
using CovenPad.Server.Hubs;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace CovenPad.Server.Tests;

public sealed class PairingSessionTests
{
    [Fact]
    public async Task PairingCookie_IsPersistentAndSurvivesServerRestart()
    {
        var keysPath = Path.Combine(Path.GetTempPath(), $"covenpad_keys_{Guid.NewGuid():N}");
        var devices = new TestDeviceRepository();
        var cookies = new CookieContainer();
        TestHost? host = null;

        try
        {
            host = await TestHost.StartAsync(0, keysPath, devices, cookies);
            var port = host.Client.BaseAddress!.Port;
            var inviteResponse = await host.Client.PostAsync("/api/v1/pairing/invite", null);
            Assert.True(inviteResponse.IsSuccessStatusCode);
            var inviteId = await ReadPropertyAsync(inviteResponse, "inviteId");
            var verificationCode = await ReadPropertyAsync(inviteResponse, "verificationCode");

            var requestResponse = await host.Client.PostAsync("/api/v1/pairing/request", JsonContent(
                new { inviteId, deviceName = "Test iPhone", verificationCode }));
            Assert.True(requestResponse.IsSuccessStatusCode);
            var requestId = await ReadPropertyAsync(requestResponse, "requestId");

            var keyboardOnly = await host.Client.PostAsync($"/api/v1/pairing/approve/{requestId}", JsonContent(
                new { permissions = new[] { "DesktopKeyboard" } }));
            Assert.Equal(HttpStatusCode.BadRequest, keyboardOnly.StatusCode);

            var approveResponse = await host.Client.PostAsync($"/api/v1/pairing/approve/{requestId}", JsonContent(
                new { permissions = new[] { "MediaRead", "AudioControl" } }));
            Assert.True(approveResponse.IsSuccessStatusCode);

            using (var otherClient = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = host.Client.BaseAddress })
            {
                var rejectedStatus = await otherClient.GetAsync($"/api/v1/pairing/request/{requestId}");
                Assert.Equal(HttpStatusCode.NotFound, rejectedStatus.StatusCode);
                var rejectedComplete = await otherClient.PostAsync("/api/v1/pairing/complete", JsonContent(
                    new { requestId }));
                Assert.Equal(HttpStatusCode.NotFound, rejectedComplete.StatusCode);
            }

            var completeResponse = await host.Client.PostAsync("/api/v1/pairing/complete", JsonContent(
                new { requestId }));
            Assert.True(completeResponse.IsSuccessStatusCode);
            var setCookie = completeResponse.Headers.TryGetValues("Set-Cookie", out var values)
                ? string.Join(";", values)
                : string.Empty;
            Assert.True(setCookie.Contains("expires=", StringComparison.OrdinalIgnoreCase),
                $"Expected a persistent cookie with Expires, got: {setCookie}");

            var meBeforeRestart = await host.Client.GetAsync("/api/v1/me");
            Assert.Equal(HttpStatusCode.OK, meBeforeRestart.StatusCode);
            var capabilities = await host.Client.GetAsync("/api/v1/capabilities");
            Assert.Equal(HttpStatusCode.OK, capabilities.StatusCode);

            await host.DisposeAsync();
            host = null;

            host = await TestHost.StartAsync(port, keysPath, devices, cookies);
            var meAfterRestart = await host.Client.GetAsync("/api/v1/me");
            Assert.Equal(HttpStatusCode.OK, meAfterRestart.StatusCode);
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            if (Directory.Exists(keysPath)) Directory.Delete(keysPath, true);
        }
    }

    private static StringContent JsonContent(object value) =>
        new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task<string> ReadPropertyAsync(HttpResponseMessage response, string name)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty(name).GetString()!;
    }

    private sealed class TestHost : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly CovenPadServer _server;

        private TestHost(ServiceProvider provider, CovenPadServer server, HttpClient client)
        {
            _provider = provider;
            _server = server;
            Client = client;
        }

        public HttpClient Client { get; }

        public static async Task<TestHost> StartAsync(int port, string keysPath,
            TestDeviceRepository devices, CookieContainer cookies)
        {
            var capabilities = Substitute.For<ICapabilityService>();
            capabilities.GetCapabilitiesAsync(Arg.Any<CancellationToken>()).Returns(new CapabilityState());

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IDeviceRepository>(devices);
            services.AddSingleton<IPairingService>(new PairingService(devices));
            services.AddSingleton(capabilities);
            services.AddSingleton<StateRevisionCounter>();
            var provider = services.BuildServiceProvider();
            var server = new CovenPadServer(provider);
            var options = new ServerOptions
            {
                LocalIp = "127.0.0.1",
                Port = port,
                UseHttps = false,
                WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
                DataProtectionKeysPath = keysPath
            };
            await server.StartAsync(options);

            var handler = new HttpClientHandler { CookieContainer = cookies, UseCookies = true, UseProxy = false };
            var client = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{options.Port}") };
            return new TestHost(provider, server, client);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _server.DisposeAsync();
            await _provider.DisposeAsync();
        }
    }

    private sealed class TestDeviceRepository : IDeviceRepository
    {
        private readonly Dictionary<string, DeviceInfo> _items = new();

        public Task<IReadOnlyList<DeviceInfo>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DeviceInfo>>(_items.Values.Where(d => d.DeletedAt is null).ToArray());

        public Task<DeviceInfo?> GetByIdAsync(string id, CancellationToken ct = default) =>
            Task.FromResult(_items.TryGetValue(id, out var device) ? device : null);

        public Task<DeviceInfo> AddAsync(DeviceInfo device, CancellationToken ct = default)
        {
            _items[device.Id] = device;
            return Task.FromResult(device);
        }

        public Task UpdatePermissionsAsync(string id, DevicePermissions permissions, CancellationToken ct = default)
        {
            if (_items.TryGetValue(id, out var device)) device.Permissions = permissions;
            return Task.CompletedTask;
        }

        public Task RenameAsync(string id, string displayName, CancellationToken ct = default)
        {
            if (_items.TryGetValue(id, out var device)) device.DisplayName = displayName;
            return Task.CompletedTask;
        }

        public Task RevokeAsync(string id, CancellationToken ct = default)
        {
            if (_items.TryGetValue(id, out var device)) device.RevokedAt = DateTimeOffset.UtcNow;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string id, CancellationToken ct = default)
        {
            if (_items.TryGetValue(id, out var device))
            {
                device.RevokedAt ??= DateTimeOffset.UtcNow;
                device.DeletedAt = DateTimeOffset.UtcNow;
            }
            return Task.CompletedTask;
        }

        public Task TouchAsync(string id, CancellationToken ct = default)
        {
            if (_items.TryGetValue(id, out var device)) device.LastSeenAt = DateTimeOffset.UtcNow;
            return Task.CompletedTask;
        }
    }
}
