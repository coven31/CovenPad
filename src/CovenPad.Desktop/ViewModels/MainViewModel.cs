using CovenPad.Core;
using CovenPad.Server;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;

namespace CovenPad.Desktop.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly CovenPadServer _server;
    private readonly IServiceProvider _services;

    [ObservableProperty] private string _serverStatus = "";
    [ObservableProperty] private bool _serverReady;
    [ObservableProperty] private string _serverUrl = "—";
    [ObservableProperty] private ObservableObject _currentView;

    public string Version => $"{Language.T("Версия", "Version")} {AppInfo.Version}";

    public MainViewModel(CovenPadServer server, IServiceProvider services)
    {
        _server = server;
        _services = services;
        CurrentView = services.GetRequiredService<DashboardViewModel>();
        _server.StateChanged += OnServerStateChanged;
        Language.Current.Changed += OnLanguageChanged;
        UpdateServerStatus();
    }

    public void RefreshServerStatus() => UpdateServerStatus();

    private void OnServerStateChanged()
    {
        if (System.Windows.Application.Current is { } app && !app.Dispatcher.CheckAccess())
            app.Dispatcher.BeginInvoke(RefreshServerStatus);
        else RefreshServerStatus();
    }

    private void UpdateServerStatus()
    {
        var state = _server.GetState();
        ServerReady = state == ServerState.Ready;
        ServerStatus = Language.ServerLabel(state);
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(Version));
        UpdateServerStatus();
    }

    public void Dispose()
    {
        _server.StateChanged -= OnServerStateChanged;
        Language.Current.Changed -= OnLanguageChanged;
    }

    public void SetServerUrl(string url)
    {
        ServerUrl = url;
        UpdateServerStatus();
    }

    [RelayCommand]
    private void NavigateToDashboard()
    {
        var dashboard = _services.GetRequiredService<DashboardViewModel>();
        CurrentView = dashboard;
        if (dashboard.RefreshCommand.CanExecute(null)) dashboard.RefreshCommand.Execute(null);
    }
    [RelayCommand]
    private void NavigateToDevices() => CurrentView = _services.GetRequiredService<DevicesViewModel>();
    [RelayCommand]
    private void NavigateToMedia() => CurrentView = _services.GetRequiredService<MediaViewModel>();
    [RelayCommand]
    private void NavigateToAudio() => CurrentView = _services.GetRequiredService<AudioViewModel>();
    [RelayCommand]
    private void NavigateToTransfers() => CurrentView = _services.GetRequiredService<TransfersViewModel>();
    [RelayCommand]
    private void NavigateToText() => CurrentView = _services.GetRequiredService<TextViewModel>();
    [RelayCommand]
    private void NavigateToSettings() => CurrentView = _services.GetRequiredService<SettingsViewModel>();
    [RelayCommand]
    private void NavigateToDiagnostics() => CurrentView = _services.GetRequiredService<DiagnosticsViewModel>();
}
