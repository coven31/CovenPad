using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static CovenPad.Desktop.Language;

namespace CovenPad.Desktop.ViewModels;

public partial class MediaViewModel(IMediaService media) : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title))] private MediaSnapshot? _nowPlaying;
    [ObservableProperty] private IReadOnlyList<MediaSnapshot> _sessions = [];
    [ObservableProperty] private string _statusText = "";
    public string Title => NowPlaying?.Title ?? T("Ничего не играет", "Nothing playing");
    private bool _visible;

    internal void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        if (visible)
        {
            media.SnapshotChanged += OnSnapshotChanged;
            media.SessionsChanged += Refresh;
            Refresh();
        }
        else
        {
            media.SnapshotChanged -= OnSnapshotChanged;
            media.SessionsChanged -= Refresh;
        }
    }

    private void OnSnapshotChanged(MediaSnapshot? snap) =>
        App.Current.Dispatcher.BeginInvoke(() => { if (_visible) NowPlaying = snap; });

    private void Refresh() => App.Current.Dispatcher.BeginInvoke(() =>
    {
        if (_visible && LoadCommand.CanExecute(null)) LoadCommand.Execute(null);
    });

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            NowPlaying = await media.GetSnapshotAsync();
            Sessions = await media.GetSessionsAsync();
            StatusText = "";
        }
        catch { StatusText = T("Медиасервис недоступен.", "Media service unavailable."); }
    }

    private async Task ControlAsync(Func<CancellationToken, Task<bool>> control)
    {
        try
        {
            StatusText = await control(default) ? "" :
                T("Плеер не поддерживает это действие.", "The player does not support this action.");
        }
        catch { StatusText = T("Не удалось управлять плеером.", "Could not control the player."); }
    }

    [RelayCommand] private Task ToggleAsync() => ControlAsync(media.ToggleAsync);
    [RelayCommand] private Task NextAsync() => ControlAsync(media.NextAsync);
    [RelayCommand] private Task PreviousAsync() => ControlAsync(media.PreviousAsync);
}

public partial class AudioViewModel(IAudioService audio) : ObservableObject
{
    [ObservableProperty] private AudioSnapshot? _snapshot;
    [ObservableProperty] private IReadOnlyList<AudioSessionInfo> _sessions = [];
    [ObservableProperty] private int _masterVolume;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MuteLabel))] private bool _muted;
    [ObservableProperty] private string _statusText = "";
    public string MuteLabel => Muted ? T("Включить звук", "Unmute") : T("Выключить звук", "Mute");
    private bool _visible;

    internal void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        if (visible)
        {
            audio.SnapshotChanged += OnAudioChanged;
            audio.SessionsChanged += RefreshSessions;
            if (LoadCommand.CanExecute(null)) LoadCommand.Execute(null);
        }
        else
        {
            audio.SnapshotChanged -= OnAudioChanged;
            audio.SessionsChanged -= RefreshSessions;
        }
    }

    private void OnAudioChanged(AudioSnapshot snap) =>
        App.Current.Dispatcher.BeginInvoke(() => { if (_visible) Apply(snap); });

    private void Apply(AudioSnapshot snap)
    {
        Snapshot = snap;
        MasterVolume = snap.MasterVolume;
        Muted = snap.Muted;
    }

    private void RefreshSessions() => App.Current.Dispatcher.BeginInvoke(() =>
    {
        if (_visible && LoadSessionsCommand.CanExecute(null)) LoadSessionsCommand.Execute(null);
    });

    [RelayCommand]
    private async Task LoadSessionsAsync()
    {
        try { Sessions = await audio.GetSessionsAsync(); }
        catch { StatusText = T("Не удалось обновить микшер.", "Could not refresh the mixer."); }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            Apply(await audio.GetSnapshotAsync());
            StatusText = "";
            await LoadSessionsAsync();
        }
        catch { StatusText = T("Аудиосервис недоступен.", "Audio service unavailable."); }
    }

    private async Task ControlAsync(Func<Task> control)
    {
        try
        {
            await control();
            Apply(await audio.GetSnapshotAsync());
            StatusText = "";
        }
        catch { StatusText = T("Не удалось изменить параметры звука.", "Could not change audio settings."); }
    }

    [RelayCommand] private Task SetVolumeAsync() => ControlAsync(() => audio.SetMasterVolumeAsync(Math.Clamp(MasterVolume, 0, 100)));
    [RelayCommand] private Task ToggleMuteAsync() => ControlAsync(() => audio.SetMuteAsync(!Muted));
}
