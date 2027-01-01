using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Infrastructure.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using static CovenPad.Desktop.Language;

namespace CovenPad.Desktop.ViewModels;

public partial class DevicesViewModel : ObservableObject, IDisposable
{
    private readonly IDeviceRepository _devices;
    private readonly IPairingService _pairing;
    private readonly System.Windows.Threading.DispatcherTimer _pairingTimer;

    [ObservableProperty] private ObservableCollection<DeviceInfo> _devicesList = new();
    [ObservableProperty] private ObservableCollection<DevicePairingRequest> _pendingRequestsList = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedName), nameof(DesktopLabel), nameof(KeyboardLabel), nameof(CanToggleKeyboard))]
    private DeviceInfo? _selectedDevice;
    [ObservableProperty] private string _statusMessage = "";
    public string SelectedName => SelectedDevice?.DisplayName ?? T("Выберите устройство в списке", "Select a device");
    public string DesktopLabel => SelectedDevice?.Permissions.Has(DevicePermission.DesktopControl) == true
        ? T("Отключить рабочий стол", "Disable desktop access")
        : T("Разрешить рабочий стол", "Allow desktop access");
    public bool CanToggleKeyboard => SelectedDevice is { IsTrusted: true } device && device.Permissions.Has(DevicePermission.DesktopControl);
    public string KeyboardLabel => SelectedDevice?.Permissions.Has(DevicePermission.DesktopKeyboard) == true
        ? T("Отключить клавиатуру", "Disable keyboard")
        : T("Разрешить клавиатуру", "Allow keyboard");
    private static string LoadError => T("Не удалось обновить список устройств.", "Could not refresh devices.");

    public DevicesViewModel(IDeviceRepository devices, IPairingService pairing)
    {
        _devices = devices;
        _pairing = pairing;
        _pairing.RequestPending += OnPairingRequestPending;
        _pairing.DeviceAdded += OnDeviceAdded;
        _pairing.DeviceRevoked += OnDeviceRevoked;
        Current.Changed += OnLanguageChanged;

        // Only pending requests need an expiry check. Device changes are event-driven.
        _pairingTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pairingTimer.Tick += OnPairingTimerTick;
        _pairingTimer.Start();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var all = await _devices.GetAllAsync();
            var pending = await _pairing.GetPendingRequestsAsync();
            var selectedId = SelectedDevice?.Id;
            DevicesList = new ObservableCollection<DeviceInfo>(all);
            PendingRequestsList = new ObservableCollection<DevicePairingRequest>(pending);
            SelectedDevice = selectedId is null
                ? null
                : DevicesList.FirstOrDefault(device => device.Id == selectedId);
            if (StatusMessage == LoadError) StatusMessage = string.Empty;
        }
        catch
        {
            StatusMessage = LoadError;
        }
    }

    private async void OnPairingTimerTick(object? sender, EventArgs e)
    {
        if (PendingRequestsList.Count == 0) return;
        try
        {
            var pending = await _pairing.GetPendingRequestsAsync();
            if (!PendingRequestsList.SequenceEqual(pending))
                PendingRequestsList = new ObservableCollection<DevicePairingRequest>(pending);
        }
        catch { StatusMessage = LoadError; }
    }

    private void OnDeviceAdded(DeviceInfo device) => RunOnUi(() => _ = LoadAsync());
    private void OnDeviceRevoked(string id) => RunOnUi(() => _ = LoadAsync());
    private void OnLanguageChanged()
    {
        StatusMessage = "";
        OnPropertyChanged(nameof(SelectedName));
        OnPropertyChanged(nameof(DesktopLabel));
        OnPropertyChanged(nameof(KeyboardLabel));
    }

    private void OnPairingRequestPending(DevicePairingRequest request) =>
        RunOnUi(() => _ = LoadAsync());

    private static void RunOnUi(Action action)
    {
        if (System.Windows.Application.Current is { } app && !app.Dispatcher.CheckAccess())
            app.Dispatcher.BeginInvoke(action);
        else action();
    }

    [RelayCommand]
    private async Task ToggleDesktopAsync(DeviceInfo? device)
    {
        if (device?.IsTrusted != true) return;
        var enable = !device.Permissions.Has(DevicePermission.DesktopControl);
        try
        {
            await _pairing.SetDesktopAccessAsync(device.Id, enable);
            StatusMessage = enable
                ? T("Экран и мышь доступны по HTTPS без повторного подтверждения. HTTPS включается в настройках.",
                    "The screen and mouse are available over HTTPS without further approval. Enable HTTPS in Settings.")
                : T("Доступ к рабочему столу отключён.", "Desktop access disabled.");
            await LoadAsync();
        }
        catch { StatusMessage = T("Не удалось изменить доступ к рабочему столу.", "Could not change desktop access."); }
    }

    [RelayCommand]
    private async Task ToggleKeyboardAsync(DeviceInfo? device)
    {
        if (device?.IsTrusted != true || !device.Permissions.Has(DevicePermission.DesktopControl)) return;
        var enable = !device.Permissions.Has(DevicePermission.DesktopKeyboard);
        try
        {
            await _pairing.SetKeyboardAccessAsync(device.Id, enable);
            StatusMessage = enable
                ? T("Телефон может вводить текст и сочетания клавиш в активное окно Windows по HTTPS.",
                    "This phone can type and send shortcuts to the active window over HTTPS.")
                : T("Ввод с клавиатуры отключён.", "Keyboard access disabled.");
            await LoadAsync();
        }
        catch { StatusMessage = T("Не удалось изменить доступ к клавиатуре.", "Could not change keyboard access."); }
    }

    [RelayCommand]
    private async Task RenameAsync(DeviceInfo? device)
    {
        if (device is null)
        {
            StatusMessage = T("Выберите устройство в списке.", "Select a device.");
            return;
        }
        var dialog = new Views.DeviceNameDialog(device.DisplayName)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.DeviceName)) return;
        try
        {
            await _devices.RenameAsync(device.Id, dialog.DeviceName);
            StatusMessage = T($"Название изменено: {dialog.DeviceName}", $"Renamed to {dialog.DeviceName}");
            await LoadAsync();
        }
        catch
        {
            StatusMessage = T("Не удалось переименовать устройство.", "Could not rename the device.");
        }
    }

    [RelayCommand]
    private async Task RevokeAsync(DeviceInfo? device)
    {
        if (device is null)
        {
            StatusMessage = T("Выберите устройство в списке.", "Select a device.");
            return;
        }
        var result = System.Windows.MessageBox.Show(
            T($"Отозвать доступ устройства «{device.DisplayName}»? Текущая сессия будет завершена.",
                $"Revoke access for “{device.DisplayName}”? The current session will end."),
            T("Отозвать доступ", "Revoke access"), System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No);
        if (result != System.Windows.MessageBoxResult.Yes) return;
        try
        {
            await _pairing.RevokeAsync(device.Id);
            StatusMessage = T($"Доверие отозвано: {device.DisplayName}", $"Access revoked for {device.DisplayName}");
            await LoadAsync();
        }
        catch
        {
            StatusMessage = T("Не удалось отозвать доступ.", "Could not revoke access.");
        }
    }

    [RelayCommand]
    private async Task DeleteAsync(DeviceInfo? device)
    {
        if (device is null)
        {
            StatusMessage = T("Выберите устройство в списке.", "Select a device.");
            return;
        }
        var result = System.Windows.MessageBox.Show(
            T($"Удалить запись устройства «{device.DisplayName}» из списка?\n\nПолученные файлы и история передач останутся на компьютере.",
                $"Remove “{device.DisplayName}” from the list?\n\nReceived files and transfer history will stay on this PC."),
            T("Удалить устройство", "Remove device"), System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No);
        if (result != System.Windows.MessageBoxResult.Yes) return;
        try
        {
            await _pairing.DeleteAsync(device.Id);
            StatusMessage = T($"Запись удалена: {device.DisplayName}", $"Removed: {device.DisplayName}");
            await LoadAsync();
        }
        catch
        {
            StatusMessage = T("Не удалось удалить запись устройства.", "Could not remove the device.");
        }
    }

    public void Dispose()
    {
        _pairingTimer.Stop();
        _pairing.RequestPending -= OnPairingRequestPending;
        _pairing.DeviceAdded -= OnDeviceAdded;
        _pairing.DeviceRevoked -= OnDeviceRevoked;
        Current.Changed -= OnLanguageChanged;
    }
}

public partial class DiagnosticsViewModel : ObservableObject, IDisposable
{
    private readonly INetworkService _network;
    private readonly CovenPad.Server.CovenPadServer _server;
    private readonly IPairingService _pairing;
    private readonly SqliteConnectionFactory _database;

    [ObservableProperty] private ObservableCollection<string> _checks = new();
    [ObservableProperty] private ObservableCollection<string> _pairingLog = new();
    [ObservableProperty] private string _serverState = "—";

    public DiagnosticsViewModel(INetworkService network, CovenPad.Server.CovenPadServer server, IPairingService pairing,
        SqliteConnectionFactory database)
    {
        _network = network;
        _server = server;
        _pairing = pairing;
        _database = database;
        _pairing.DiagnosticsChanged += OnPairingDiagnosticsChanged;
        Current.Changed += OnLanguageChanged;
        RunDiagnosticsCommand.Execute(null);
    }

    [RelayCommand]
    private async Task RunDiagnosticsAsync()
    {
        Checks = new ObservableCollection<string>();
        IReadOnlyList<NetworkState> networks;
        try { networks = _network.GetAvailableInterfaces(); }
        catch { networks = []; }
        AddCheck(T("Сетевой адаптер", "Network adapter"), networks.Count > 0);
        AddCheck(T("Локальный адрес", "Local IP address"), networks.Any(i => i.IPv4Address is not null));
        AddCheck(T("Запуск Kestrel", "Kestrel running"), _server.GetState() == CovenPad.Server.ServerState.Ready);
        RefreshPairingLog();
        AddCheck("SQLite", await Task.Run(_database.CheckHealth));
    }

    private void OnLanguageChanged()
    {
        if (RunDiagnosticsCommand.CanExecute(null)) RunDiagnosticsCommand.Execute(null);
    }

    private void RefreshPairingLog() => PairingLog = new ObservableCollection<string>(
        _pairing.GetDiagnosticLog().Reverse().Select(DiagnosticText.Localize));

    private void OnPairingDiagnosticsChanged()
    {
        if (System.Windows.Application.Current is { } app && !app.Dispatcher.CheckAccess())
            app.Dispatcher.BeginInvoke(RefreshPairingLog);
        else RefreshPairingLog();
    }

    private void AddCheck(string name, bool ok) =>
        Checks.Add($"{name,-28} {(ok ? "OK" : T("ОШИБКА", "ERROR"))}");

    public void Dispose()
    {
        _pairing.DiagnosticsChanged -= OnPairingDiagnosticsChanged;
        Current.Changed -= OnLanguageChanged;
    }
}
