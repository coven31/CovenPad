using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Server;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CovenPad.Desktop.ViewModels;

public partial class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly CovenPadServer _server;
    private readonly IMediaService? _media;
    private readonly IAudioService? _audio;
    private readonly IDeviceRepository _devices;
    private readonly ITransferRepository _transfers;

    [ObservableProperty] private string _serverStatus = "—";
    [ObservableProperty] private bool _serverReady;
    [ObservableProperty] private int _deviceCount;
    [ObservableProperty] private int _activeTransferCount;
    [ObservableProperty] private MediaSnapshot? _nowPlaying;
    [ObservableProperty] private AudioSnapshot? _audioSnapshot;
    [ObservableProperty] private string _mediaTitle = "";
    [ObservableProperty] private string _mediaArtist = "";
    [ObservableProperty] private string _statusMessage = "";

    public DashboardViewModel(CovenPadServer server, IMediaService? media, IAudioService? audio,
        IDeviceRepository devices, ITransferRepository transfers)
    {
        _server = server;
        _media = media;
        _audio = audio;
        _devices = devices;
        _transfers = transfers;
        if (_media is not null) _media.SnapshotChanged += OnMediaChanged;
        if (_audio is not null) _audio.SnapshotChanged += OnAudioChanged;
        _server.StateChanged += OnServerStateChanged;
        Language.Current.Changed += OnLanguageChanged;
        UpdateServerState();
        RefreshCommand.Execute(null);
    }

    private void OnServerStateChanged()
    {
        if (System.Windows.Application.Current is { } app && !app.Dispatcher.CheckAccess())
            app.Dispatcher.BeginInvoke(UpdateServerState);
        else UpdateServerState();
    }

    private void UpdateServerState()
    {
        var state = _server.GetState();
        ServerReady = state == ServerState.Ready;
        ServerStatus = Language.ServerLabel(state);
    }

    private void OnLanguageChanged()
    {
        UpdateServerState();
        SetMedia(NowPlaying);
        StatusMessage = "";
    }

    private void OnMediaChanged(MediaSnapshot? snap) => App.Current.Dispatcher.BeginInvoke(() => SetMedia(snap));
    private void OnAudioChanged(AudioSnapshot snap) => App.Current.Dispatcher.BeginInvoke(() => AudioSnapshot = snap);

    private void SetMedia(MediaSnapshot? snap)
    {
        NowPlaying = snap;
        MediaTitle = snap?.Title ?? Language.T("Сейчас ничего не воспроизводится", "Nothing playing");
        MediaArtist = snap?.Artist ?? "";
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        UpdateServerState();
        try
        {
            DeviceCount = (await _devices.GetAllAsync()).Count(d => d.IsTrusted);
            ActiveTransferCount = (await _transfers.GetActiveAsync()).Count;
            SetMedia(_media is null ? null : await _media.GetSnapshotAsync());
            AudioSnapshot = _audio is null ? null : await _audio.GetSnapshotAsync();
            StatusMessage = "";
        }
        catch { StatusMessage = Language.T("Не удалось обновить все данные.", "Some information could not be refreshed."); }
    }

    public void Dispose()
    {
        if (_media is not null) _media.SnapshotChanged -= OnMediaChanged;
        if (_audio is not null) _audio.SnapshotChanged -= OnAudioChanged;
        _server.StateChanged -= OnServerStateChanged;
        Language.Current.Changed -= OnLanguageChanged;
    }
}
