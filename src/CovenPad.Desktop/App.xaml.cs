using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Services;
using CovenPad.Desktop.Services;
using CovenPad.Desktop.ViewModels;
using CovenPad.Infrastructure.Files;
using CovenPad.Infrastructure.Storage;
using CovenPad.Infrastructure.Windows;
using CovenPad.Server;
using CovenPad.Server.Hubs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CovenPad.Desktop;

public partial class App : System.Windows.Application
{
    private ServiceProvider? _provider;
    private CovenPadServer? _server;
    private TrayService? _tray;
    private Mutex? _mutex;
    private string _appDataDir = string.Empty;
    private string _lanIp = "127.0.0.1";
    private bool _shuttingDown;
    private readonly CancellationTokenSource _stopping = new();
    private Task? _maintenance;
    private Task? _initialization;
    private SettingsViewModel? _settingsViewModel;
    private X509Certificate2? _certificate;

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);
        _ = StartupAsync();
    }

    private async Task StartupAsync()
    {
      try
      {
        // 1. Single instance mutex (current user)
        _mutex = new Mutex(true, @"Local\coven31.CovenPad", out bool createdNew);
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            System.Windows.MessageBox.Show("CovenPad уже запущен. / CovenPad is already running.", "CovenPad",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // 2. Create app directories
        _appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CovenPad");
        foreach (var sub in new[] { "", "Logs", "Cache", "Transfers", "Certificates", "Keys" })
            Directory.CreateDirectory(Path.Combine(_appDataDir, sub));

        // 3. DI container
        _provider = BuildServiceProvider();

        // 4. SQLite init + migrations (back up foreign/incompatible DB first)
        var dbPath = Path.Combine(_appDataDir, "covenpad.db");
        DatabaseInitializer.BackupForeignDatabaseIfNeeded(dbPath, msg =>
            _provider?.GetService<ILogger<App>>()?.LogInformation("DB: {Msg}", msg));
        var factory = _provider.GetRequiredService<SqliteConnectionFactory>();
        await DatabaseInitializer.InitializeAsync(factory);
        await TransferRepository.ReconcileUploadsAsync(factory);

        // 5. Load settings
        var settingsRepo = _provider.GetRequiredService<ISettingsRepository>();
        var settings = await settingsRepo.LoadAsync();
        Language.Current.Apply(settings.Language);
        _provider.GetRequiredService<ThemeService>().Apply(settings.Theme);
        if (!Core.Validation.SettingsValidator.ValidatePort(settings.Port).Ok) settings.Port = new AppSettings().Port;

        // 5b. Resolve LAN IP synchronously (used for the server bind and pairing URLs)
        _lanIp = ResolveLanIp(settings);
        var certificates = _provider.GetRequiredService<LocalHttpsCertificate>();
        certificates.Address = _lanIp;
        if (_lanIp != "127.0.0.1" && _lanIp != settings.SelectedLocalIp)
        {
            settings.SelectedLocalIp = _lanIp;
            await settingsRepo.SaveAsync(settings);
        }
        _settingsViewModel = _provider.GetRequiredService<SettingsViewModel>();
        _settingsViewModel.Load(settings);
        var url = $"{(settings.HttpsConfigured ? "https" : "http")}://{_lanIp}:{settings.Port}";

        // 6. Main window
        var mainVm = _provider.GetRequiredService<MainViewModel>();
        var pairing = _provider.GetRequiredService<IPairingService>();
        var window = new MainWindow(mainVm, pairing, url);
        window.DataContext = mainVm;
        MainWindow = window;

        // 7. Tray
        _tray = new TrayService(window, mainVm);
        _provider.GetRequiredService<IRemoteDesktopService>().ActivityStarted +=
            () => Dispatcher.BeginInvoke(() => { if (!_shuttingDown) _tray?.ShowDesktopActivity(); });
        window.Closing += OnWindowClosing;

        window.Show();

        // 8. Start background services (non-blocking)
        _initialization = InitializeBackgroundAsync(settings, mainVm, url);
        _maintenance = Task.Run(() => MaintainHistoryAsync(_provider, _stopping.Token));
      }
      catch (Exception ex)
      {
          WriteCrash(ex);
          // Failed startup: exit the process so it does not linger holding the DB/locks.
          System.Windows.Application.Current.Shutdown();
      }
    }

    private void WriteCrash(Exception ex)
    {
        try
        {
            var dir = string.IsNullOrEmpty(_appDataDir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CovenPad")
                : _appDataDir;
            var crashFile = Path.Combine(dir, "Logs", "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(crashFile)!);
            File.AppendAllText(crashFile, $"{DateTimeOffset.Now:O} {ex}{Environment.NewLine}");
        }
        catch { }
    }

    private static async Task MaintainHistoryAsync(ServiceProvider provider, CancellationToken ct)
    {
        var files = provider.GetRequiredService<IFileTransferService>();
        var logger = provider.GetRequiredService<ILogger<App>>();
        using var daily = new PeriodicTimer(TimeSpan.FromDays(1));
        try
        {
            do
            {
                try { await files.ClearExpiredHistoryAsync(ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Unable to clean transfer history");
                }
            } while (await daily.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task InitializeBackgroundAsync(AppSettings settings, MainViewModel mainVm, string url)
    {
        try
        {
            var provider = _provider!;
            if (settings.HttpsConfigured)
            {
                try
                {
                    var certificates = provider.GetRequiredService<LocalHttpsCertificate>();
                    _certificate = await Task.Run(certificates.GetOrCreate);
                }
                catch (Exception ex)
                {
                    provider.GetRequiredService<ILogger<App>>().LogError(ex, "Unable to load HTTPS certificate");
                    mainVm.ServerStatus = Language.T("Ошибка сертификата HTTPS", "HTTPS certificate error");
                    return;
                }
            }
            // Init Windows media service
            if (provider.GetService<IMediaService>() is WindowsMediaService media)
                await media.InitializeAsync();

            // Start Kestrel server
            if (_shuttingDown) return;
            _server = provider.GetRequiredService<CovenPadServer>();
            var options = new ServerOptions
            {
                LocalIp = _lanIp,
                Port = settings.Port,
                UseHttps = settings.HttpsConfigured,
                Certificate = _certificate,
                WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
                DataProtectionKeysPath = Path.Combine(_appDataDir, "Keys")
            };
            await _server.StartAsync(options, _stopping.Token);
            mainVm.SetServerUrl(url);
            mainVm.RefreshServerStatus();
        }
        catch (Exception ex)
        {
            var logger = _provider!.GetService<ILogger<App>>();
            logger?.LogError(ex, "Background initialization failed");
            mainVm.RefreshServerStatus();
        }
    }

    /// <summary>
    /// Resolve the LAN IPv4 address the server should bind to so that other devices
    /// (iPhone) on the local network can reach it. Prefers the user's saved choice,
    /// otherwise auto-detects a private-LAN address on an active physical interface
    /// (preferring addresses that have a default gateway). Falls back to loopback.
    /// </summary>
    private string ResolveLanIp(AppSettings settings)
    {
        var network = _provider?.GetService<INetworkService>();
        var candidates = network?.GetAvailableInterfaces()
            .Where(i => i.IsAvailable && IsValidIp(i.IPv4Address) && IsPrivateLan(i.IPv4Address!))
            .ToList() ?? new List<NetworkState>();

        if (settings.SelectedLocalIp == "127.0.0.1") return "127.0.0.1";
        var best = candidates
            .OrderByDescending(i => i.IPv4Address == settings.SelectedLocalIp)
            .ThenByDescending(i => !string.IsNullOrWhiteSpace(i.Gateway))
            .FirstOrDefault();

        return best?.IPv4Address ?? "127.0.0.1";
    }

    private static bool IsValidIp(string? ip) =>
        !string.IsNullOrWhiteSpace(ip) && System.Net.IPAddress.TryParse(ip, out var addr)
        && addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

    private static bool IsPrivateLan(string ip)
    {
        if (!System.Net.IPAddress.TryParse(ip, out var addr)) return false;
        var b = addr.GetAddressBytes();
        // 10/8, 172.16/12, 192.168/16
        if (b[0] == 10) return true;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
        if (b[0] == 192 && b[1] == 168) return true;
        return false;
    }

    private ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging(b =>
        {
            b.SetMinimumLevel(LogLevel.Information);
            b.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
            b.AddProvider(new FileLoggerProvider(Path.Combine(_appDataDir, "Logs", "covenpad.log")));
        });

        // Storage
        services.AddSingleton(new SqliteConnectionFactory(Path.Combine(_appDataDir, "covenpad.db")));
        services.AddSingleton<ISettingsRepository, SettingsRepository>();
        services.AddSingleton<IDeviceRepository, DeviceRepository>();
        services.AddSingleton<ITransferRepository, TransferRepository>();
        services.AddSingleton<ITextRepository, TextRepository>();

        // Windows platform services
        services.AddSingleton<INetworkService, WindowsNetworkService>();
        services.AddSingleton<IStartupRegistration, StartupRegistration>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<ReleaseChecker>();
        services.AddSingleton<IRemoteDesktopService, WindowsRemoteDesktopService>();
        services.AddSingleton(new LocalHttpsCertificate(Path.Combine(_appDataDir, "Certificates")));
        services.AddSingleton<IMediaService, WindowsMediaService>();
        services.AddSingleton<IAudioService, WindowsAudioService>();
        services.AddSingleton<INotificationService, WindowsNotificationService>();
        services.AddSingleton(new WindowsSecretStore(Path.Combine(_appDataDir, "secrets.bin")));
        services.AddSingleton<WindowsClipboardService>();

        // File transfer
        var downloads = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var receivedDir = Path.Combine(downloads, "Downloads", "CovenPad", "Received");
        services.AddSingleton<IFileTransferService>(sp => new FileTransferService(
            sp.GetRequiredService<ITransferRepository>(),
            sp.GetRequiredService<IDeviceRepository>(),
            sp.GetRequiredService<ISettingsRepository>(),
            Path.Combine(_appDataDir, "Transfers"),
            receivedDir));

        // Core services
        services.AddSingleton<IPairingService, PairingService>();
        services.AddSingleton<ITextExchangeService, TextExchangeService>();
        services.AddSingleton<ITimerService>(sp => new TimerService(
            TimeProvider.System, sp.GetService<IMediaService>(), sp.GetService<IAudioService>()));
        services.AddSingleton<ICapabilityService>(sp => new CapabilityService(
            sp.GetService<IMediaService>(), sp.GetService<IAudioService>(),
            sp.GetRequiredService<IFileTransferService>()));

        // Server + session state
        services.AddSingleton<StateRevisionCounter>();
        services.AddSingleton<CovenPadServer>();

        // ViewModels
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<DevicesViewModel>();
        services.AddSingleton<MediaViewModel>();
        services.AddSingleton<AudioViewModel>();
        services.AddSingleton<TransfersViewModel>();
        services.AddSingleton<TextViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();

        return services.BuildServiceProvider();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_shuttingDown) return;
        if (_settingsViewModel?.SavedMinimizeToTray == true && _tray is not null && !_tray.IsForceExit)
        {
            e.Cancel = true;
            _tray.HideToTray();
            return;
        }
        _ = ShutdownAsync();
    }

    private async Task ShutdownAsync()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _stopping.Cancel();
        try
        {
            if (_initialization is not null) await _initialization;
            if (_maintenance is not null) await _maintenance;
            if (_provider is not null) await _provider.DisposeAsync();
        }
        catch (Exception ex) { WriteCrash(ex); }
        _certificate?.Dispose();
        _stopping.Dispose();
        _tray?.Dispose();
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        System.Windows.Application.Current.Shutdown();
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        if (!_shuttingDown) _ = ShutdownAsync();
        base.OnExit(e);
    }
}
