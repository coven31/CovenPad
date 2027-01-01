using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Services;
using CovenPad.Infrastructure.Files;
using CovenPad.Infrastructure.Storage;
using CovenPad.Infrastructure.Windows;
using CovenPad.Server;
using CovenPad.Server.Hubs;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace CovenPad.Infrastructure.Tests;

/// <summary>Real Kestrel, SQLite, certificate and cookie store. No access to the user's desktop or data.</summary>
public sealed class LocalServerTests : IAsyncLifetime
{
    private readonly TemporaryDatabase _database = new();
    private readonly string _root;
    private readonly ServiceProvider _services;
    private readonly CovenPadServer _server;
    private readonly DeviceRepository _devices;
    private readonly TransferRepository _transfers;
    private readonly PairingService _pairing;
    private readonly IRemoteDesktopService _desktop = Substitute.For<IRemoteDesktopService>();
    private readonly CookieContainer _cookies = new();
    private readonly ServerOptions _options;

    public LocalServerTests()
    {
        _root = _database.Root;
        var factory = _database.Factory;
        DatabaseInitializer.Initialize(factory);
        _devices = new DeviceRepository(factory);
        _transfers = new TransferRepository(factory);
        _pairing = new PairingService(_devices);
        var settings = new SettingsRepository(factory);
        var files = new FileTransferService(_transfers, _devices, settings, Path.Combine(_root, "tmp"), Path.Combine(_root, "files"));
        _services = new ServiceCollection()
            .AddSingleton<IDeviceRepository>(_devices)
            .AddSingleton<IPairingService>(_pairing)
            .AddSingleton<ITransferRepository>(_transfers)
            .AddSingleton<IFileTransferService>(files)
            .AddSingleton<ICapabilityService>(new CapabilityService(null, null, files))
            .AddSingleton<ITextExchangeService>(new TextExchangeService(new TextRepository(factory, settings)))
            .AddSingleton(_desktop)
            .AddSingleton<StateRevisionCounter>().BuildServiceProvider();
        _server = new CovenPadServer(_services);
        _options = new ServerOptions
        {
            LocalIp = "127.0.0.1",
            Port = 0,
            WebRootPath = Path.Combine(_root, "web"),
            DataProtectionKeysPath = Path.Combine(_root, "keys")
        };
        Directory.CreateDirectory(_options.WebRootPath);
    }

    private async Task<HttpClient> StartAsync(bool https)
    {
        _options.Certificate?.Dispose();
        _options.Certificate = null;
        _options.UseHttps = https;
        var handler = new HttpClientHandler { CookieContainer = _cookies, UseProxy = false };
        if (https)
        {
            var identity = new LocalHttpsCertificate(Path.Combine(_root, "certificates"));
            _options.Certificate = identity.GetOrCreate();
            using var reloaded = identity.GetOrCreate();
            Assert.Equal(_options.Certificate.Thumbprint, reloaded.Thumbprint);
            using var root = X509CertificateLoader.LoadCertificateFromFile(identity.PublicCertificatePath);
            Assert.False(root.HasPrivateKey);
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            Assert.True(chain.Build(reloaded));
            handler.ServerCertificateCustomValidationCallback = (_, peer, _, _) =>
                peer?.Thumbprint == _options.Certificate.Thumbprint;
        }
        await _server.StartAsync(_options);
        Assert.Equal(ServerState.Ready, _server.GetState());
        var client = new HttpClient(handler) { BaseAddress = new Uri($"{(https ? "https" : "http")}://127.0.0.1:{_options.Port}/api/v1/") };
        client.DefaultRequestHeaders.Add("X-CovenPad-Desktop", "1");
        return client;
    }

    private async Task<string> PairAsync(HttpClient client, params DevicePermission[] permissions)
    {
        var invite = await _pairing.CreateInviteAsync();
        var submitted = await client.PostAsJsonAsync("pairing/request", new { inviteId = invite.Id, invite.VerificationCode, deviceName = "Test" });
        var requestId = (await submitted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetString()!;
        var granted = new DevicePermissions();
        granted.Granted.UnionWith(permissions);
        var device = await _pairing.ApproveRequestAsync(requestId, granted);
        var completed = await client.PostAsJsonAsync("pairing/complete", new { requestId });
        completed.EnsureSuccessStatusCode();
        var cookie = _cookies.GetCookies(client.BaseAddress!)[_options.UseHttps ? "__Host-covenpad_session" : "covenpad_session"]!;
        Assert.Equal(_options.UseHttps, cookie.Secure);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Expires.ToUniversalTime() > DateTime.UtcNow.AddDays(390));
        return device!.Id;
    }

    [Fact]
    public async Task BookmarksAndQrLinks_AlwaysLoadTheCurrentAppShell()
    {
        await File.WriteAllTextAsync(Path.Combine(_options.WebRootPath, "index.html"), "<title>CovenPad</title>");
        using var client = await StartAsync(false);
        foreach (var route in new[] { "/", "/index.html", "/desktop", "/pairing?invite=test" })
        {
            using var response = await client.GetAsync(route);
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal("<title>CovenPad</title>", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Desktop_RequiresHttpsAndPermission_StopsImmediatelyAfterRevocation()
    {
        using var plain = await StartAsync(false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await plain.GetAsync("desktop/frame")).StatusCode);
        var id = await PairAsync(plain, DevicePermission.FileSend, DevicePermission.DesktopControl);
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.GetAsync("desktop/frame")).StatusCode);
        _desktop.DidNotReceive().CaptureFrame(Arg.Any<int?>());
        await _server.StopAsync();

        using var client = await StartAsync(true);
        var me = await client.GetAsync("me");
        me.EnsureSuccessStatusCode();
        Assert.True(_cookies.GetCookies(client.BaseAddress!)["__Host-covenpad_session"]!.Secure);
        Assert.Null(_cookies.GetCookies(client.BaseAddress!)["covenpad_session"]);
        client.DefaultRequestHeaders.Remove("X-CovenPad-Desktop");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("desktop/frame")).StatusCode);
        client.DefaultRequestHeaders.Add("X-CovenPad-Desktop", "1");
        await _pairing.SetDesktopAccessAsync(id, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("desktop/frame")).StatusCode);
        var denied = await client.GetFromJsonAsync<JsonElement>("capabilities");
        Assert.False(denied.GetProperty("desktopIntegration").GetProperty("available").GetBoolean());
        await _pairing.SetDesktopAccessAsync(id, true);
        var allowed = await client.GetFromJsonAsync<JsonElement>("state");
        Assert.True(allowed.GetProperty("capabilities").GetProperty("desktopIntegration").GetProperty("available").GetBoolean());
        Assert.True((await _devices.GetByIdAsync(id))!.Permissions.Has(DevicePermission.FileSend));
        _desktop.CaptureFrame(null).Returns(new DesktopCapture(new([1, 2, 3], 1920, 1080, new(83, 12))));
        _desktop.SendPointer(new DesktopPointer("left", .5, .25), id).Returns(true);
        var frame = await client.GetAsync("desktop/frame");
        Assert.Equal("image/jpeg", frame.Content.Headers.ContentType?.MediaType);
        Assert.True(frame.Headers.CacheControl!.NoStore);
        Assert.Equal(new byte[] { 1, 2, 3 }, await frame.Content.ReadAsByteArrayAsync());
        foreach (var invalid in new object[] { new { action = "left" }, new { x = 2, y = 0, action = "move" }, new { x = 0, y = 0, action = "other" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("desktop/pointer", invalid)).StatusCode);
        var input = new { x = .5, y = .25, action = "left" };
        client.DefaultRequestHeaders.Add("Origin", "https://other.invalid");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("desktop/pointer", input)).StatusCode);
        client.DefaultRequestHeaders.Remove("Origin");
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("desktop/pointer", input)).StatusCode);
        await _pairing.RevokeAsync(id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("desktop/frame")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("desktop/pointer", input)).StatusCode);
        _desktop.Received(1).SendPointer(Arg.Any<DesktopPointer>(), id);
        _desktop.Received(1).CaptureFrame(Arg.Any<int?>());
    }

    [Fact]
    public async Task Desktop_KeyboardRequiresSeparatePermissionAndNeverStoresText()
    {
        using var client = await StartAsync(true);
        const string url = "desktop/keyboard";
        const string text = "Привет из Safari! 🌍";
        var type = new DesktopKeyboard("A", text);
        var key = new DesktopKeyboard("A", Key: "Ctrl+V");
        var id = await PairAsync(client, DevicePermission.TextSend, DevicePermission.DesktopControl);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(url, type)).StatusCode);
        await _pairing.SetKeyboardAccessAsync(id, true);
        client.DefaultRequestHeaders.Remove("X-CovenPad-Desktop");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(url, type)).StatusCode);
        client.DefaultRequestHeaders.Add("X-CovenPad-Desktop", "1");
        client.DefaultRequestHeaders.Add("Origin", "https://other.invalid");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(url, type)).StatusCode);
        client.DefaultRequestHeaders.Remove("Origin");
        var oversized = new StringContent(JsonSerializer.Serialize(type) + new string(' ', 4096), Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.PostAsync(url, oversized)).StatusCode);
        foreach (var invalid in new[] { type with { Monitor = null }, type with { Key = "Tab" },
                     type with { Text = "a\nb" }, type with { Text = new string('w', 257) }, key with { Key = "Ctrl" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url, invalid)).StatusCode);
        _desktop.DidNotReceive().SendKeyboard(Arg.Any<DesktopKeyboard>(), Arg.Any<string>());
        _desktop.SendKeyboard(type, id).Returns(true);
        _desktop.SendKeyboard(key, id).Returns(true);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(url, type)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(url, key)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, key with { Monitor = "side" })).StatusCode);
        Assert.Empty(await _services.GetRequiredService<ITextExchangeService>().GetRecentAsync());
        Assert.DoesNotContain(_pairing.GetDiagnosticLog(), message => message.Contains(text));

        await _pairing.SetKeyboardAccessAsync(id, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(url, key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("desktop/monitors")).StatusCode);
        await _pairing.SetKeyboardAccessAsync(id, true);
        await _pairing.SetDesktopAccessAsync(id, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _pairing.SetKeyboardAccessAsync(id, true));
        await _pairing.SetDesktopAccessAsync(id, true);
        var restored = (await _devices.GetByIdAsync(id))!.Permissions;
        Assert.True(restored.Has(DevicePermission.TextSend));
        Assert.False(restored.Has(DevicePermission.DesktopKeyboard));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(url, type)).StatusCode);
        await _pairing.RevokeAsync(id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(url, key)).StatusCode);
        _desktop.Received(1).SendKeyboard(type, id);
        _desktop.Received(1).SendKeyboard(key, id);
    }

    [Fact]
    public async Task Desktop_KeyboardRequiresHttpsEvenWhenApprovedAtPairing()
    {
        using var client = await StartAsync(false);
        await PairAsync(client, DevicePermission.DesktopControl, DevicePermission.DesktopKeyboard);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync("desktop/keyboard", new DesktopKeyboard("A", Key: "Enter"))).StatusCode);
        _desktop.DidNotReceive().SendKeyboard(Arg.Any<DesktopKeyboard>(), Arg.Any<string>());
    }

    [Fact]
    public async Task Desktop_StreamRequiresSecureDesktopAccessAndValidSettings()
    {
        var query = $"desktop/stream?maxEdge=960&quality=45&monitor=A&since={Guid.NewGuid()}&fps=";
        using var plain = await StartAsync(false);
        var id = await PairAsync(plain, DevicePermission.DesktopControl);
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.GetAsync(query + "60")).StatusCode);
        await _server.StopAsync();
        using var client = await StartAsync(true);
        foreach (var fps in new[] { "0", "15", "31", "61", "120" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(query + fps)).StatusCode);
        foreach (var invalid in new[] { query.Replace("960&", "3000&"), query.Replace("45&", "95&"), query.Replace("monitor=A", "monitor=") })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(invalid + "30")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-CovenPad-Desktop");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(query + "60")).StatusCode);
        client.DefaultRequestHeaders.Add("X-CovenPad-Desktop", "1");
        await _pairing.SetDesktopAccessAsync(id, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(query + "30")).StatusCode);
        await _pairing.RevokeAsync(id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(query + "60")).StatusCode);
        _desktop.DidNotReceiveWithAnyArgs().CaptureFrame(default);
    }

    [Fact]
    public async Task Desktop_StreamDistinguishesBusySlotsCursorOnlyAndChangingFrames()
    {
        using var client = await StartAsync(true);
        await PairAsync(client, DevicePermission.DesktopControl);
        var previous = Guid.NewGuid();
        var current = Guid.NewGuid();
        _desktop.CaptureFrame(960, "B", 45).Returns(
            new DesktopCapture(null, Throttled: true), new(null, Throttled: true),
            new(new([1, 2], 800, 450, new(1, 4), previous, "B")),
            new(new([3, 4, 5], 800, 450, null, current, "B")),
            new(new([99], 800, 450, null, Guid.NewGuid(), "A")));
        const string query = "?maxEdge=960&monitor=B&quality=45";
        var busy = await client.GetAsync("desktop/frame" + query);
        Assert.Equal(HttpStatusCode.NoContent, busy.StatusCode);
        Assert.Equal("1", busy.Headers.GetValues("X-CovenPad-Throttled").Single());
        var stream = await client.GetAsync($"desktop/stream{query}&fps=60&since={previous}");
        Assert.Equal("application/vnd.covenpad.frames", stream.Content.Headers.ContentType?.MediaType);
        Assert.True(stream.Headers.CacheControl!.NoStore);
        var bytes = await stream.Content.ReadAsByteArrayAsync();
        Assert.Equal(2 * 52 + 3, bytes.Length);
        int Number(int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at));
        Assert.Equal(0, Number(0));
        Assert.Equal(1, Number(4));
        Assert.Equal(4, Number(8));
        Assert.Equal(previous.ToString("D"), Encoding.ASCII.GetString(bytes, 16, 36));
        Assert.Equal(3, Number(52));
        Assert.Equal(-1, Number(56));
        Assert.Equal(-1, Number(60));
        Assert.True(Number(64) >= Number(12));
        Assert.Equal(current.ToString("D"), Encoding.ASCII.GetString(bytes, 68, 36));
        Assert.Equal(new byte[] { 3, 4, 5 }, bytes[104..]);
    }

    [Fact]
    public async Task Desktop_ConcurrentViewersKeepTheirTurnUntilTheCaptureSlotOpens()
    {
        using var client = await StartAsync(true);
        await PairAsync(client, DevicePermission.DesktopControl);
        var firstAttempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _desktop.CaptureFrame(960, "A", 75).Returns(_ =>
        {
            calls.Enqueue("A");
            if (firstAttempt.TrySetResult())
                return new DesktopCapture(null, Throttled: true) { RetryAfter = TimeSpan.FromMilliseconds(30) };
            return new(new([1], 800, 450, null, Guid.NewGuid(), "A"));
        });
        _desktop.CaptureFrame(960, "B", 45).Returns(_ =>
        {
            calls.Enqueue("B");
            return new DesktopCapture(new([2], 400, 640, null, Guid.NewGuid(), "B"));
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var first = client.GetByteArrayAsync("desktop/frame?maxEdge=960&monitor=A&quality=75", timeout.Token);
        await firstAttempt.Task.WaitAsync(timeout.Token);
        var second = client.GetByteArrayAsync("desktop/frame?maxEdge=960&monitor=B&quality=45", timeout.Token);
        Assert.Equal(new byte[] { 1 }, await first);
        Assert.Equal(new byte[] { 2 }, await second);
        Assert.Equal(new[] { "A", "A", "B" }, calls.ToArray());
    }

    [Fact]
    public async Task Desktop_StreamRechecksPermissionsBetweenCaptures()
    {
        using var client = await StartAsync(true);
        var id = await PairAsync(client, DevicePermission.DesktopControl);
        var count = 0;
        _desktop.CaptureFrame(960, "A", 75).Returns(_ =>
        {
            Interlocked.Increment(ref count);
            return new DesktopCapture(new([1, 2], 800, 450, null, Guid.NewGuid(), "A"));
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var response = await client.GetAsync($"desktop/stream?maxEdge=960&quality=75&monitor=A&fps=30&since={Guid.NewGuid()}",
            HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        await body.ReadExactlyAsync(new byte[54], timeout.Token);
        await _pairing.SetDesktopAccessAsync(id, false);
        var after = Volatile.Read(ref count);
        await body.CopyToAsync(Stream.Null, timeout.Token);
        Assert.InRange(count, after, after + 1);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("desktop/frame")).StatusCode);
    }

    [Fact]
    public async Task Desktop_StoppingServerEndsChangingFrameStreamWithoutWaitingForRenewal()
    {
        using var client = await StartAsync(true);
        await PairAsync(client, DevicePermission.DesktopControl);
        _desktop.CaptureFrame(960, "A", 75).Returns(_ =>
            new DesktopCapture(new([1, 2], 800, 450, null, Guid.NewGuid(), "A")));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var response = await client.GetAsync($"desktop/stream?maxEdge=960&quality=75&monitor=A&fps=60&since={Guid.NewGuid()}",
            HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        await body.ReadExactlyAsync(new byte[54], timeout.Token);
        var finished = body.CopyToAsync(Stream.Null, timeout.Token);
        await _server.StopAsync(timeout.Token);
        await finished;
        Assert.False(timeout.IsCancellationRequested);
    }

    [Fact]
    public async Task Desktop_AdaptiveFrameReportsPhysicalSizeAndCursor_AndBoundsEncodingSize()
    {
        using var client = await StartAsync(true);
        await PairAsync(client, DevicePermission.DesktopControl);
        _desktop.CaptureFrame(1170).Returns(new DesktopCapture(new([1, 2], 3840, 2160, new(3610, 42))));
        _desktop.CaptureFrame(1920).Returns(new DesktopCapture(new([3, 4], 3840, 2160, null)));
        var frame = await client.GetAsync("desktop/frame?maxEdge=1170");
        Assert.Equal("3840", frame.Headers.GetValues("X-CovenPad-Width").Single());
        Assert.Equal("2160", frame.Headers.GetValues("X-CovenPad-Height").Single());
        Assert.Equal("3610", frame.Headers.GetValues("X-CovenPad-Cursor-X").Single());
        Assert.Equal("42", frame.Headers.GetValues("X-CovenPad-Cursor-Y").Single());
        Assert.True(frame.Headers.CacheControl!.NoStore);
        Assert.Equal(new byte[] { 1, 2 }, await frame.Content.ReadAsByteArrayAsync());
        var otherMonitor = await client.GetAsync("desktop/frame?maxEdge=1920");
        otherMonitor.EnsureSuccessStatusCode();
        Assert.False(otherMonitor.Headers.Contains("X-CovenPad-Cursor-X"));
        Assert.False(otherMonitor.Headers.Contains("X-CovenPad-Cursor-Y"));
        foreach (var size in new[] { -1, 639, 1921, int.MaxValue })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"desktop/frame?maxEdge={size}")).StatusCode);
        _desktop.Received(2).CaptureFrame(Arg.Any<int?>());
    }

    [Fact]
    public async Task Desktop_TouchpadCommandsRequireExplicitDeltasAndCurrentPermission()
    {
        using var client = await StartAsync(true);
        var id = await PairAsync(client, DevicePermission.DesktopControl);
        _desktop.SendPointer(Arg.Any<DesktopPointer>(), id).Returns(true);
        var move = new { dx = -45, dy = 133, action = "move" };
        var click = new { dx = 0, dy = 0, action = "left" };
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("desktop/pointer", move)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("desktop/pointer", click)).StatusCode);
        _desktop.Received().SendPointer(new DesktopPointer("move", Dx: -45, Dy: 133), id);
        _desktop.Received().SendPointer(new DesktopPointer("left", Dx: 0, Dy: 0), id);
        foreach (var invalid in new object[] {
            new { action = "move", dx = 42 },
            new { action = "move", dx = -65536, dy = 30 },
            new { action = "move", dx = .75, dy = 1 },
            new { action = "move", dx = 0, dy = 0, x = .5, y = .4 },
            new { action = "left", dx = 1, dy = 0 },
            new { action = "unknown", dx = 0, dy = 0 },
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("desktop/pointer", invalid)).StatusCode);
        await _pairing.SetDesktopAccessAsync(id, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("desktop/pointer", move)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("desktop/frame?maxEdge=1170")).StatusCode);
        _desktop.Received(2).SendPointer(Arg.Any<DesktopPointer>(), id);
        _desktop.Received().ReleasePointer(id);
    }

    [Fact]
    public async Task Desktop_SecondaryMonitorAndUnchangedImageKeepPhysicalCursorMetadata()
    {
        using var client = await StartAsync(true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("desktop/monitors")).StatusCode);
        var id = await PairAsync(client, DevicePermission.DesktopControl);
        _desktop.GetMonitors().Returns([new DesktopMonitor("A", 1920, 1080, true), new DesktopMonitor("B", 900, 1600, false)]);
        var screens = await client.GetFromJsonAsync<DesktopMonitor[]>("desktop/monitors");
        Assert.Equal("B", screens![1].Id);
        var frameId = Guid.NewGuid();
        _desktop.CaptureFrame(1280, "B", 85).Returns(new DesktopCapture(new([8, 4], 900, 1600, new(7, 45), frameId, "B")));
        const string url = "desktop/frame?monitor=B&maxEdge=1280&quality=85";
        var first = await client.GetAsync(url);
        Assert.Equal("1", first.Headers.GetValues("X-CovenPad-Frame-Stream").Single());
        Assert.Equal("B", first.Headers.GetValues("X-CovenPad-Monitor").Single());
        Assert.Equal(frameId.ToString(), first.Headers.GetValues("X-CovenPad-Frame-Id").Single());
        Assert.Equal(2, (await first.Content.ReadAsByteArrayAsync()).Length);
        var repeat = await client.GetAsync(url + "&since=" + frameId);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        Assert.Equal("45", repeat.Headers.GetValues("X-CovenPad-Cursor-Y").Single());
        Assert.Empty(await repeat.Content.ReadAsByteArrayAsync());
        foreach (var invalid in new[] { "quality=34", "quality=91", "monitor=x%2Fy", "since=invalid" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("desktop/frame?" + invalid)).StatusCode);
        await _pairing.SetDesktopAccessAsync(id, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("desktop/monitors")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url + "&since=" + frameId)).StatusCode);
    }

    [Fact]
    public async Task Desktop_WheelAndDragAreBoundToTheAuthenticatedDevice()
    {
        using var client = await StartAsync(true);
        var id = await PairAsync(client, DevicePermission.DesktopControl);
        var dragId = Guid.NewGuid();
        _desktop.SendPointer(Arg.Any<DesktopPointer>(), id).Returns(true);
        foreach (var action in new[] { "down", "hold", "move", "up" })
        {
            var command = new DesktopPointer(action, Dx: 0, Dy: 0, Monitor: "secondary", DragId: dragId);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("desktop/pointer", command)).StatusCode);
            _desktop.Received().SendPointer(command, id);
        }
        var wheel = new DesktopPointer("wheel", Dx: 0, Dy: 0, Monitor: "secondary", Wheel: -120);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("desktop/pointer", wheel)).StatusCode);
        foreach (var invalid in new[] { wheel with { Wheel = 0 }, wheel with { Wheel = -1201 }, wheel with { DragId = dragId },
                     new DesktopPointer("down", Dx: 0, Dy: 0), new DesktopPointer("up", 1, 0, DragId: dragId) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("desktop/pointer", invalid)).StatusCode);
        _desktop.Received(5).SendPointer(Arg.Any<DesktopPointer>(), id);
        await _pairing.RevokeAsync(id);
        _desktop.Received(1).ReleasePointer(id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("desktop/pointer", wheel)).StatusCode);
    }

    [Fact]
    public async Task Certificate_UsesConsistentIdentityPerAddress_RejectsWrongPublicRoot()
    {
        var identity = new LocalHttpsCertificate(Path.Combine(_root, "certificates")) { Address = "192.168.10.11" };
        var fingerprints = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            using var cert = identity.GetOrCreate();
            Assert.True(cert.MatchesHostname("192.168.10.11"));
            Assert.Equal("CN=CovenPad Local 192.168.10.11", cert.Issuer);
            return cert.Thumbprint;
        })));
        Assert.Equal("CovenPad-192.168.10.11.cer", Path.GetFileName(identity.PublicCertificatePath));
        var first = Assert.Single(fingerprints.Distinct());
        identity.Address = "192.168.10.12";
        using var second = identity.GetOrCreate();
        Assert.NotEqual(first, second.Thumbprint);
        var secondRoot = identity.PublicCertificatePath;
        identity.Address = "192.168.10.11";
        using var restored = identity.GetOrCreate();
        Assert.Equal(first, restored.Thumbprint);
        File.Copy(secondRoot, identity.PublicCertificatePath, true);
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => identity.GetOrCreate());
    }

    [Fact]
    public async Task PersistentHttpsSession_SurvivesRestart_RemainsPrivateOnHttp_AndCanBeForgotten()
    {
        using var first = await StartAsync(true);
        var id = await PairAsync(first, DevicePermission.DesktopControl);
        await _server.StopAsync();

        using var http = await StartAsync(false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("me")).StatusCode);
        Assert.Empty(_cookies.GetCookies(http.BaseAddress!));
        await _server.StopAsync();

        using var second = await StartAsync(true);
        var restored = await second.GetFromJsonAsync<JsonElement>("me");
        Assert.Equal(id, restored.GetProperty("deviceId").GetString());
        (await second.PostAsync("logout", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("me")).StatusCode);
        Assert.True((await _devices.GetByIdAsync(id))!.IsTrusted);
    }

    [Fact]
    public async Task UploadQueueReportsTheDeviceLimitAndAcceptsNewWorkAfterCancellation()
    {
        using var client = await StartAsync(false);
        await PairAsync(client, DevicePermission.FileSend);
        var file = new { fileName = "demo.bin", sizeBytes = 1 };
        var first = await client.PostAsJsonAsync("transfers", file);
        first.EnsureSuccessStatusCode();
        var id = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transferId").GetString();
        (await client.PostAsJsonAsync("transfers", file)).EnsureSuccessStatusCode();
        var blocked = await client.PostAsJsonAsync("transfers", file);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var problem = await blocked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("transfer_limit", problem.GetProperty("type").GetString());
        Assert.Equal(2, problem.GetProperty("limit").GetInt32());
        (await client.PostAsync($"transfers/{id}/cancel", null)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("transfers", file)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task ResumeAfterRestartValidatesSelectionAndSkipsExistingChunksOnlyForTheOwner()
    {
        var data = new byte[4 * 1024 * 1024 + 3];
        new Random(23).NextBytes(data);
        static string Hash(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        var file = new { fileName = "sent.bin", sizeBytes = data.Length, sha256 = Hash(data) };
        using var first = await StartAsync(true);
        await PairAsync(first, DevicePermission.FileSend);
        var response = await first.PostAsJsonAsync("transfers", file);
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transferId").GetString();
        (await first.PutAsync($"transfers/{id}/chunks/1", new ByteArrayContent(data[^3..]))).EnsureSuccessStatusCode();
        await _server.StopAsync();
        using var client = await StartAsync(true);
        var state = await client.GetFromJsonAsync<JsonElement>($"transfers/{id}");
        Assert.Equal(1, state.GetProperty("receivedChunks")[0].GetInt32());
        var url = $"transfers/{id}/resume";
        var proof = new ResumeUploadRequest(file.fileName, data.Length, file.sha256, 1, Hash(data[^3..]));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, proof with { ReceivedSha256 = Hash([0]) })).StatusCode);
        var foreign = await _devices.AddAsync(new DeviceInfo { DisplayName = "Other" });
        var other = await _transfers.CreateAsync(new TransferInfo { DeviceId = foreign.Id, Direction = TransferDirection.Upload });
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"transfers/{other.Id}/resume", proof)).StatusCode);
        var resume = await client.PostAsJsonAsync(url, proof);
        resume.EnsureSuccessStatusCode();
        var plan = await resume.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, plan.GetProperty("chunkCount").GetInt32());
        Assert.Equal(1, plan.GetProperty("receivedChunks")[0].GetInt32());
        (await client.PutAsync($"transfers/{id}/chunks/0", new ByteArrayContent(data[..^3]))).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"transfers/{id}/complete", new { file.sha256 })).EnsureSuccessStatusCode();
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(_root, "files", file.fileName)));
    }

    [Fact]
    public async Task UploadAndClear_AreScopedToDeviceDirectionAndFinishedTransfers()
    {
        using var client = await StartAsync(false);
        var id = await PairAsync(client, DevicePermission.FileSend, DevicePermission.TextSend);
        var other = await _devices.AddAsync(new DeviceInfo { DisplayName = "Other" });
        var hidden = await _transfers.CreateAsync(new TransferInfo { DeviceId = id, Direction = TransferDirection.Download, State = TransferState.Completed });
        var foreign = await _transfers.CreateAsync(new TransferInfo { DeviceId = other.Id, State = TransferState.Completed });
        var exchange = _services.GetRequiredService<ITextExchangeService>();
        await exchange.SendAsync(id, "out");
        var incoming = await exchange.SendToDeviceAsync(id, "incoming");
        var messages = await client.GetFromJsonAsync<JsonElement[]>("text");
        Assert.Equal("out", Assert.Single(messages!).GetProperty("content").GetString());
        (await client.DeleteAsync("text")).EnsureSuccessStatusCode();
        Assert.NotNull(await exchange.GetByIdAsync(incoming.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"transfers/{hidden.Id}")).StatusCode);
        var create = await client.PostAsJsonAsync("transfers", new { fileName = "ok.bin", sizeBytes = 3 });
        var uploadId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transferId").GetString()!;
        var put = await client.PutAsync($"transfers/{uploadId}/chunks/0", new ByteArrayContent([5, 6, 7]));
        Assert.Equal(3, (await put.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("receivedBytes").GetInt64());
        var list = await client.GetFromJsonAsync<JsonElement[]>("transfers");
        Assert.Equal(uploadId, Assert.Single(list!).GetProperty("id").GetString());
        Assert.False(list![0].TryGetProperty("receivedChunks", out _));
        (await client.DeleteAsync("transfers")).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"transfers/{uploadId}/complete", new { })).EnsureSuccessStatusCode();
        var clear = await client.DeleteAsync($"transfers?deviceId={other.Id}");
        Assert.Equal(1, (await clear.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("removed").GetInt32());
        Assert.NotNull(await _transfers.GetByIdAsync(foreign.Id));
        Assert.NotNull(await _transfers.GetByIdAsync(hidden.Id));
        Assert.Null(await _transfers.GetByIdAsync(uploadId));
        Assert.Equal(new byte[] { 5, 6, 7 }, await File.ReadAllBytesAsync(Path.Combine(_root, "files", "ok.bin")));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        await _services.DisposeAsync();
        _options.Certificate?.Dispose();
        _database.Dispose();
    }
}
