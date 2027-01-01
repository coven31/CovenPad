using System.Collections.ObjectModel;
using System.Windows;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static CovenPad.Desktop.Language;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace CovenPad.Desktop.ViewModels;

public partial class TransfersViewModel : ObservableObject, IAsyncDisposable
{
    private const int RecentLimit = 100;
    private readonly ITransferRepository _transfers;
    private readonly IFileTransferService _files;
    private readonly IDeviceRepository _devices;
    private readonly IPairingService _pairing;
    private Dictionary<string, TransferInfo>? _duringRefresh;
    private int _deviceRevision;
    private bool _disposed;

    public PublicationQueue Queue { get; }
    [ObservableProperty] private ObservableCollection<TransferRow> _transfersList = [];
    [ObservableProperty] private ObservableCollection<DeviceInfo> _devicesList = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PublishCommand)), NotifyPropertyChangedFor(nameof(RecipientHint))]
    private DeviceInfo? _selectedDevice;
    [ObservableProperty] private string _statusMessage = "";
    public string RecipientHint => CanPublish()
        ? T("Перетащите файлы из Проводника сюда или выберите их кнопкой. На телефоне откройте «Файлы» и скачайте копии.",
            "Drop files from Explorer here or use the button. On your phone, open Files and download the copies.")
        : DevicesList.Count == 0
            ? T("Нужно доверенное устройство с разрешением «Получение файлов».", "Pair a trusted device with the Receive files permission.")
            : T("Выберите получателя перед отправкой.", "Choose a recipient before sending files.");

    public TransfersViewModel(ITransferRepository transfers, IFileTransferService files, IDeviceRepository devices,
        IPairingService pairing)
    {
        _transfers = transfers;
        _files = files;
        _devices = devices;
        _pairing = pairing;
        _files.TransferChanged += OnTransferChanged;
        _files.HistoryCleared += OnHistoryCleared;
        _pairing.DeviceRevoked += OnDeviceRevoked;
        _pairing.PermissionsChanged += OnPermissionsChanged;
        _pairing.DeviceAdded += OnDeviceAdded;
        Queue = new PublicationQueue(files);
        Queue.Published += OnPublished;
        Current.Changed += OnLanguageChanged;
    }

    private void OnLanguageChanged()
    {
        StatusMessage = "";
        OnPropertyChanged(nameof(RecipientHint));
        foreach (var job in Queue.Items) job.RefreshLanguage();
        foreach (var row in TransfersList) row.RefreshLanguage();
    }

    private void OnPublished(TransferInfo file) => StatusMessage =
        T($"Можно скачать на телефоне: {file.OriginalName}", $"Available on the phone: {file.OriginalName}");

    private void OnTransferChanged(TransferInfo transfer) =>
        Application.Current?.Dispatcher.BeginInvoke(() => ApplyTransfer(transfer));

    internal void ApplyTransfer(TransferInfo transfer)
    {
        if (_disposed) return;
        if (_duringRefresh != null) _duringRefresh[transfer.Id] = transfer;
        var now = Environment.TickCount64;
        var existing = TransfersList.FirstOrDefault(row => row.Id == transfer.Id);
        if (existing != null) existing.Update(transfer, now);
        else
        {
            var index = 0;
            while (index < TransfersList.Count && TransfersList[index].CreatedAt > transfer.CreatedAt) index++;
            TransfersList.Insert(index, new TransferRow(transfer, now));
        }
        TrimHistory();
    }

    private void TrimHistory()
    {
        // Every active transfer must remain accessible for cancellation, however old it is.
        for (var index = TransfersList.Count - 1; index >= RecentLimit; index--)
            if (!TransfersList[index].Active) TransfersList.RemoveAt(index);
    }

    private void OnHistoryCleared(string? deviceId) =>
        Application.Current?.Dispatcher.BeginInvoke(() => _ = RefreshTransfersAsync());

    private async Task RefreshTransfersAsync()
    {
        var changes = _duringRefresh = new();
        try
        {
            var recent = await _transfers.GetRecentAsync(RecentLimit);
            var active = await _transfers.GetActiveAsync();
            if (changes != _duringRefresh || _disposed) return;
            // Progress delivered while SQLite was being read takes priority over the snapshots.
            var rows = changes.Values.Concat(active).Concat(recent).DistinctBy(f => f.Id)
                .OrderByDescending(f => f.CreatedAt).Select(f => new TransferRow(f));
            TransfersList = new ObservableCollection<TransferRow>(rows);
            TrimHistory();
        }
        catch { StatusMessage = T("Не удалось обновить историю передач.", "Could not refresh transfer history."); }
        finally { if (changes == _duringRefresh) _duringRefresh = null; }
    }

    private void OnDeviceRevoked(string id) => Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        if (_disposed) return;
        _deviceRevision++;
        if (SelectedDevice?.Id == id) SelectedDevice = null;
        if (DevicesList.FirstOrDefault(d => d.Id == id) is { } device) DevicesList.Remove(device);
        OnPropertyChanged(nameof(RecipientHint));
        if (Queue.CancelForDevice(id)) StatusMessage = T("Доступ отозван. Подготовка файлов остановлена.",
            "Access revoked. File preparation stopped.");
    });

    private void OnDeviceAdded(DeviceInfo device) => OnPermissionsChanged(device.Id);
    private void OnPermissionsChanged(string id) =>
        Application.Current?.Dispatcher.BeginInvoke(() => _ = RefreshRecipientsAsync());

    private async Task RefreshRecipientsAsync()
    {
        var revision = ++_deviceRevision;
        try
        {
            var devices = (await _devices.GetAllAsync())
                .Where(d => d.IsTrusted && d.Permissions.Has(DevicePermission.FileReceive))
                .OrderBy(d => d.DisplayName).ToArray();
            if (revision != _deviceRevision || _disposed) return;
            var selectedId = SelectedDevice?.Id;
            DevicesList = new ObservableCollection<DeviceInfo>(devices);
            SelectedDevice = selectedId == null && devices.Length == 1
                ? devices[0] : devices.FirstOrDefault(d => d.Id == selectedId);
            OnPropertyChanged(nameof(RecipientHint));
            foreach (var id in Queue.Items.Select(j => j.DeviceId).Except(devices.Select(d => d.Id)).ToArray())
                Queue.CancelForDevice(id);
        }
        catch
        {
            if (revision != _deviceRevision || _disposed) return;
            SelectedDevice = null;
            DevicesList.Clear();
            OnPropertyChanged(nameof(RecipientHint));
            StatusMessage = T("Не удалось обновить список устройств.", "Could not refresh devices.");
        }
    }

    [RelayCommand]
    private Task LoadAsync() => Task.WhenAll(RefreshTransfersAsync(), RefreshRecipientsAsync());

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        var result = MessageBox.Show(
            T("Очистить историю всех устройств?\n\nФайлы на диске и активные передачи сохранятся. Ссылки на скачивание из истории перестанут работать.",
              "Clear history for all devices?\n\nFiles on disk and active transfers will be kept. Download links in the history will stop working."),
            T("Очистить историю передач", "Clear transfer history"), MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No);
        if (result != MessageBoxResult.Yes) return;
        try
        {
            var count = await Task.Run(() => _files.ClearHistoryAsync());
            StatusMessage = count == 0 ? T("История уже пуста.", "History is already empty.")
                : T($"Удалено записей: {count}. Файлы сохранены.", $"Entries removed: {count}. Files were kept.");
        }
        catch { StatusMessage = T("Не удалось очистить историю передач.", "Could not clear transfer history."); }
    }

    internal bool CanPublish() => !_disposed && SelectedDevice is { IsTrusted: true } target &&
        target.Permissions.Has(DevicePermission.FileReceive);

    [RelayCommand(CanExecute = nameof(CanPublish))]
    private void Publish()
    {
        if (!CanPublish() || SelectedDevice is not { } target) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true, CheckFileExists = true, DereferenceLinks = false,
            Title = T($"Выбрать файлы для «{target.DisplayName}»", $"Choose files for “{target.DisplayName}”")
        };
        if (dialog.ShowDialog() == true) AddFiles(target, dialog.FileNames);
    }

    internal bool AddFiles(DeviceInfo device, IEnumerable<string> paths)
    {
        var count = CanPublish() && SelectedDevice?.Id == device.Id ? Queue.Enqueue(device, paths) : 0;
        StatusMessage = count > 0
            ? T($"Добавлено в очередь: {count}. Получатель: {device.DisplayName}.", $"Queued: {count}. Recipient: {device.DisplayName}.")
            : T("Проверьте получателя и выбранные файлы.", "Check the recipient and the selected files.");
        return count > 0;
    }

    [RelayCommand]
    private async Task CancelIncomingAsync(TransferRow? row)
    {
        if (row?.CanCancel != true) return;
        var result = MessageBox.Show(
            T($"Отменить передачу «{row.OriginalName}» и удалить её незавершённую копию?",
              $"Cancel the transfer of “{row.OriginalName}” and remove the incomplete copy?"),
            T("Отменить передачу", "Cancel transfer"), MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No);
        if (result != MessageBoxResult.Yes || !row.CanCancel) return;
        try
        {
            await Task.Run(() => _files.CancelAsync(row.Id));
            StatusMessage = T("Передача отменена.", "Transfer cancelled.");
        }
        catch { StatusMessage = T("Не удалось отменить передачу. Обновите список.", "Could not cancel the transfer. Refresh the list."); }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _files.TransferChanged -= OnTransferChanged;
        _files.HistoryCleared -= OnHistoryCleared;
        _pairing.DeviceRevoked -= OnDeviceRevoked;
        _pairing.PermissionsChanged -= OnPermissionsChanged;
        _pairing.DeviceAdded -= OnDeviceAdded;
        Current.Changed -= OnLanguageChanged;
        Queue.Published -= OnPublished;
        await Queue.DisposeAsync();
    }
}
