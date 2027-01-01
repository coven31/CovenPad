using System.Collections.ObjectModel;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Validation;
using CovenPad.Infrastructure.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static CovenPad.Desktop.Language;

namespace CovenPad.Desktop.ViewModels;

public partial class TextViewModel : ObservableObject, IDisposable
{
    private readonly ITextExchangeService _exchange;
    private readonly IDeviceRepository _devices;
    private readonly WindowsClipboardService _clipboard;
    private int _historyVersion;
    private bool _refreshing;
    private bool _disposed;

    [ObservableProperty] private ObservableCollection<TextMessage> _messages = new();
    [ObservableProperty] private ObservableCollection<DeviceInfo> _devicesList = new();
    [ObservableProperty] private DeviceInfo? _selectedDevice;
    [ObservableProperty] private string _textInput = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public TextViewModel(ITextExchangeService exchange, IDeviceRepository devices, WindowsClipboardService clipboard)
    {
        _exchange = exchange;
        _devices = devices;
        _clipboard = clipboard;
        _exchange.MessageReceived += OnMessageReceived;
        _exchange.MessagesRemoved += OnMessagesRemoved;
        Current.Changed += OnLanguageChanged;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var devices = (await _devices.GetAllAsync())
                .Where(d => d.IsTrusted && d.Permissions.Has(DevicePermission.TextReceive))
                .OrderBy(d => d.DisplayName).ToArray();
            var selected = SelectedDevice?.Id;
            DevicesList = new ObservableCollection<DeviceInfo>(devices);
            SelectedDevice = selected == null && devices.Length == 1 ? devices[0] : devices.FirstOrDefault(d => d.Id == selected);
            await LoadHistoryAsync();
        }
        catch { StatusMessage = T("Не удалось загрузить сообщения.", "Could not load messages."); }
    }

    private async Task LoadHistoryAsync()
    {
        _historyVersion++;
        if (_refreshing || _disposed) return;
        _refreshing = true;
        try
        {
            // The service already merges transient and saved messages. A second merge with
            // the old UI collection would resurrect deleted and expired messages.
            while (!_disposed)
            {
                var version = _historyVersion;
                var history = await _exchange.GetRecentAsync();
                if (version != _historyVersion) continue;
                if (!_disposed) Messages = new ObservableCollection<TextMessage>(history);
                break;
            }
        }
        catch { StatusMessage = T("Не удалось загрузить сообщения.", "Could not load messages."); }
        finally { _refreshing = false; }
    }

    private void OnMessagesRemoved(string? deviceId) => RunOnUi(() =>
    {
        if (_disposed) return;
        if (deviceId == null) Messages.Clear();
        else
            for (var i = Messages.Count - 1; i >= 0; i--)
                if (Messages[i].DeviceId == deviceId) Messages.RemoveAt(i);
        _ = LoadHistoryAsync();
    });

    [RelayCommand]
    private async Task SendMessageAsync()
    {
        if (SelectedDevice is not { } target)
        {
            StatusMessage = T("Выберите доверенное устройство.", "Select a trusted device.");
            return;
        }
        var (ok, error) = TextValidator.Validate(TextInput);
        if (!ok)
        {
            StatusMessage = T(error ?? "Некорректное сообщение", string.IsNullOrWhiteSpace(TextInput)
                ? "The message is empty." : $"Limit: {TextValidator.MaxMessageChars} characters.");
            return;
        }
        try
        {
            var message = TextInput;
            var recipient = await _devices.GetByIdAsync(target.Id);
            if (recipient is not { IsTrusted: true } || !recipient.Permissions.Has(DevicePermission.TextReceive))
            {
                if (SelectedDevice?.Id == target.Id) SelectedDevice = null;
                DevicesList.Remove(target);
                StatusMessage = T("Устройство больше не может получать текст.", "This device can no longer receive text.");
                return;
            }
            await _exchange.SendToDeviceAsync(target.Id, message);
            if (TextInput == message) TextInput = string.Empty;
            StatusMessage = T($"Отправлено: {target.DisplayName}", $"Sent to {target.DisplayName}");
        }
        catch
        {
            StatusMessage = T("Не удалось отправить сообщение.", "Could not send this message.");
        }
    }

    [RelayCommand]
    private void CopyMessage(TextMessage message)
    {
        StatusMessage = _clipboard.TrySetText(message.Content)
            ? T("Текст скопирован в буфер Windows.", "Text copied to the Windows clipboard.")
            : T("Буфер обмена Windows недоступен.", "Windows clipboard unavailable.");
    }

    private void OnMessageReceived(TextMessage message)
    {
        RunOnUi(() =>
        {
            if (_disposed || Messages.Any(existing => existing.Id == message.Id)) return;
            _historyVersion++;
            Messages.Insert(0, message);
            while (Messages.Count > 100) Messages.RemoveAt(Messages.Count - 1);
            StatusMessage = message.Direction == TransferDirection.Upload
                ? T("Получено сообщение с устройства.", "Received a message from the device.")
                : T("Сообщение отправлено устройству.", "Message sent to the device.");
        });
    }

    private static void RunOnUi(Action action)
    {
        if (System.Windows.Application.Current is { } app && !app.Dispatcher.CheckAccess())
            app.Dispatcher.BeginInvoke(action);
        else action();
    }

    private void OnLanguageChanged() => StatusMessage = "";

    public void Dispose()
    {
        _disposed = true;
        _exchange.MessageReceived -= OnMessageReceived;
        _exchange.MessagesRemoved -= OnMessagesRemoved;
        Current.Changed -= OnLanguageChanged;
    }
}
