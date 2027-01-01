using System.Security.Cryptography;
using System.Text.Json;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Services;
using CovenPad.Infrastructure.Files;
using CovenPad.Infrastructure.Storage;
using CovenPad.Infrastructure.Windows;
using CovenPad.Server;
using CovenPad.Server.Hubs;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

// Test-only loopback host. Playwright controls the owner through stdin, not an HTTP endpoint.
// No real desktop, media, clipboard, system certificate store or application profile.
if (!Console.IsInputRedirected || !Console.IsOutputRedirected || !File.Exists("dist/index.html"))
    throw new InvalidOperationException("Run through the CovenPad browser tests after building the web app.");

const int chunkSize = 65536;
var root = Directory.CreateTempSubdirectory("covenpad_browser_");
string Local(string name) => Path.Combine(root.FullName, name);
try
{
    var factory = new SqliteConnectionFactory(Local("test.db"));
    DatabaseInitializer.Initialize(factory);
    var devices = new DeviceRepository(factory);
    var transfers = new TransferRepository(factory);
    var pairing = new PairingService(devices);
    var settings = new SettingsRepository(factory);
    await settings.SaveAsync(new AppSettings { MaxChunkSizeBytes = chunkSize });
    var files = new FileTransferService(transfers, devices, settings, Local("temp"), Local("received"));
    var exchange = new TextExchangeService(new TextRepository(factory, settings));
    using var desktop = new TestDesktop();
    await using var services = new ServiceCollection()
        .AddSingleton<IDeviceRepository>(devices)
        .AddSingleton<IPairingService>(pairing)
        .AddSingleton<ITransferRepository>(transfers)
        .AddSingleton<IFileTransferService>(files)
        .AddSingleton<IRemoteDesktopService>(desktop)
        .AddSingleton<ICapabilityService>(new CapabilityService(null, null, files))
        .AddSingleton<ITextExchangeService>(exchange)
        .AddSingleton<StateRevisionCounter>().BuildServiceProvider();
    using var certificate = new LocalHttpsCertificate(Local("certificates")).GetOrCreate();
    await using var server = new CovenPadServer(services);
    var options = new ServerOptions
    {
        LocalIp = "127.0.0.1", Port = 0, UseHttps = true, Certificate = certificate,
        WebRootPath = Path.GetFullPath("dist"), DataProtectionKeysPath = Local("keys")
    };
    await server.StartAsync(options);
    if (server.GetState() != ServerState.Ready) throw new InvalidOperationException("Kestrel is not ready.");
    var invite = await pairing.CreateInviteAsync();
    Console.WriteLine(JsonSerializer.Serialize(new { port = options.Port, invite.Id, invite.VerificationCode }));
    var request = await Console.In.ReadLineAsync();
    if (request is null) return;
    if (request != "approve") throw new InvalidOperationException("Expected a pairing request.");
    var permissions = new DevicePermissions();
    permissions.Granted.UnionWith([DevicePermission.FileReceive, DevicePermission.FileSend,
        DevicePermission.TextReceive, DevicePermission.TextSend]);
    var pending = (await pairing.GetPendingRequestsAsync()).Single();
    if (pending.InviteId != invite.Id) throw new InvalidOperationException("Unexpected invitation.");
    var device = await pairing.ApproveRequestAsync(pending.Id, permissions)
        ?? throw new InvalidOperationException("Could not approve the test phone.");
    Console.WriteLine("ok");

    while (await Console.In.ReadLineAsync() is { } command)
    {
        switch (command)
        {
            case "allow-screen":
                await pairing.SetDesktopAccessAsync(device.Id, true);
                break;
            case "animate":
            case "still":
                desktop.Animate(command == "animate");
                break;
            case "allow-keyboard":
                await pairing.SetKeyboardAccessAsync(device.Id, true);
                break;
            case "disable-keyboard":
                await pairing.SetKeyboardAccessAsync(device.Id, false);
                break;
            case "verify-keyboard":
                desktop.CheckKeyboard();
                if ((await exchange.GetRecentAsync()).Count != 0)
                    throw new InvalidOperationException("Keyboard input must not enter text history.");
                break;
            case "disable-screen":
                desktop.CheckDrag(released: false);
                await pairing.SetDesktopAccessAsync(device.Id, false);
                desktop.CheckDrag(released: true);
                break;
            case "fill-uploads":
                await files.CreateUploadAsync(device.Id, "first.bin", 16, null);
                await files.CreateUploadAsync(device.Id, "second.bin", 16, null);
                break;
            case "free-upload":
                var active = await transfers.GetActiveAsync(deviceId: device.Id);
                await files.CancelAsync(active.Single(t => t.OriginalName == "first.bin").Id);
                break;
            case "prepare":
                var data = Enumerable.Repeat((byte)42, 2 * chunkSize + 1).ToArray();
                var partial = await files.CreateUploadAsync(device.Id, "partial.bin", data.Length,
                    "application/octet-stream", Convert.ToHexStringLower(SHA256.HashData(data)));
                await files.WriteChunkAsync(partial.Id, 0, new MemoryStream(data, 0, chunkSize));
                await File.WriteAllTextAsync(Local("from-pc.txt"), "CovenPad: Windows → phone");
                await files.CreateDownloadAsync(device.Id, Local("from-pc.txt"));
                break;
            case "verify":
                var inbox = Local("received");
                var uploaded = await File.ReadAllBytesAsync(Path.Combine(inbox, "partial.bin"));
                if (uploaded.Length != 2 * chunkSize + 1 || uploaded.Any(b => b != 42) ||
                    await File.ReadAllTextAsync(Path.Combine(inbox, "phone.txt")) != "Hello from iPhone" ||
                    new FileInfo(Path.Combine(inbox, "empty.bin")).Length != 0 ||
                    Directory.EnumerateFiles(Local("temp")).Any())
                    throw new InvalidDataException("Incorrect upload contents or leftover temporary files.");
                break;
            case "reply":
                var message = (await exchange.GetRecentAsync()).Single();
                if (message.DeviceId != device.Id || message.Content != "Hello, PC!")
                    throw new InvalidDataException("Unexpected message.");
                await exchange.SendToDeviceAsync(device.Id, "Hello, iPhone!");
                break;
            case "revoke":
                await pairing.RevokeAsync(device.Id);
                break;
            default:
                throw new InvalidOperationException("Unknown test command.");
        }
        Console.WriteLine("ok");
    }
}
finally
{
    SqliteConnection.ClearAllPools();
    root.Delete(recursive: true);
}
