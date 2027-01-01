using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using QRCoder;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Orientation = System.Windows.Controls.Orientation;
using static CovenPad.Desktop.Language;

namespace CovenPad.Desktop.Views;

public partial class PairingWindow : Window
{
    private readonly IPairingService _pairing;
    private readonly DispatcherTimer _timer;
    private readonly bool _createdInvite;
    private PairingRequest? _invite;
    private readonly ObservableCollection<DevicePairingRequest> _pending = new();
    private readonly Dictionary<string, Border> _requestCards = new();

    private static readonly (DevicePermission Perm, string Ru, string En)[] PermissionOptions =
    {
        (DevicePermission.MediaRead, "Просмотр плеера", "View media"),
        (DevicePermission.MediaControl, "Управление плеером", "Control media"),
        (DevicePermission.AudioRead, "Просмотр громкости", "Read volume"),
        (DevicePermission.AudioControl, "Управление громкостью", "Control volume"),
        (DevicePermission.FileSend, "Отправка файлов", "Send files"),
        (DevicePermission.FileReceive, "Получение файлов", "Receive files"),
        (DevicePermission.TextSend, "Отправка текста", "Send text"),
        (DevicePermission.TextReceive, "Получение текста", "Receive text"),
        (DevicePermission.TimerControl, "Таймер сна", "Sleep timer"),
        (DevicePermission.DesktopControl, "Экран и мышь без нового подтверждения (HTTPS)", "Screen and mouse without further approval (HTTPS)"),
        (DevicePermission.DesktopKeyboard, "Ввод с клавиатуры в активное окно Windows (HTTPS)", "Type in the active window (HTTPS)"),
    };

    public PairingWindow(IPairingService pairing, string serverUrl, bool createInvite = true)
    {
        InitializeComponent();
        _pairing = pairing;
        _createdInvite = createInvite;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTimerTick;
        _timer.Start();
        Closed += OnClosed;

        if (createInvite)
        {
            _ = CreateInviteAsync(serverUrl);
        }
        else
        {
            SetBinding(TitleProperty, new TrExtension("Подтверждение устройства", "Approve device").AsBinding());
            InvitePanel.Visibility = Visibility.Collapsed;
            ConfirmationHint.Visibility = Visibility.Visible;
            _ = LoadPendingRequestsAsync();
        }
    }

    private async Task CreateInviteAsync(string serverUrl)
    {
        try
        {
            _invite = await _pairing.CreateInviteAsync();
            var url = $"{serverUrl}/pairing?invite={_invite.Id}";
            PairingUrlText.Text = url;
            VerificationCodeText.Text = _invite.VerificationCode;
            QrImage.Source = GenerateQr(url);
            UpdateCountdown();
            // A request may have arrived while this window was closed.
            await LoadPendingRequestsAsync();
        }
        catch
        {
            CountdownText.Text = T("Не удалось создать приглашение", "Could not create an invitation");
            _pairing.WriteDiagnostic("Ошибка создания приглашения");
        }
    }

    private static BitmapImage GenerateQr(string content)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(data);
        var bytes = qr.GetGraphic(8);
        using var ms = new MemoryStream(bytes);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        UpdateCountdown();
        await LoadPendingRequestsAsync();
    }

    private void UpdateCountdown()
    {
        if (_invite is null) return;
        if (_invite.Status == "Blocked")
        {
            CountdownText.Text = T("Слишком много попыток. Откройте новое приглашение.", "Too many attempts. Create a new invitation.");
            return;
        }
        var remaining = _invite.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining.TotalSeconds <= 0)
        {
            CountdownText.Text = T("Приглашение истекло", "Invitation expired");
            return;
        }
        CountdownText.Text = T($"Действительно ещё {remaining.TotalSeconds:0} сек", $"Valid for {remaining.TotalSeconds:0} more seconds");
    }

    /// <summary>Called by MainWindow on the UI thread whenever a pending request arrives.</summary>
    public void ShowRequest(DevicePairingRequest request)
    {
        if (request.Status != PairingRequestStatus.Pending) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(() => ShowRequest(request));
            return;
        }

        InvitePanel.Visibility = Visibility.Collapsed;
        ConfirmationHint.Visibility = Visibility.Visible;
        NoRequestsText.Visibility = Visibility.Collapsed;
        if (_requestCards.ContainsKey(request.Id)) return;

        _pending.Add(request);
        AddRequestItem(request);
        _pairing.WriteDiagnostic("Отображена форма подтверждения заявки");
    }

    private void AddRequestItem(DevicePairingRequest request)
    {
        var card = new Border
        {
            Style = (Style)FindResource("Card"),
            Margin = new Thickness(0, 0, 0, 8),
            Padding = new Thickness(12),
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = request.DeviceName,
            Style = (Style)FindResource("BodyText"),
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        var expires = new TextBlock
        {
            Style = (Style)FindResource("SecondaryText"),
            Margin = new Thickness(0, 4, 0, 0),
        };
        expires.SetBinding(TextBlock.TextProperty, new TrExtension($"Ожидает подтверждения до {request.ExpiresAt.LocalDateTime:T}",
            $"Waiting for approval until {request.ExpiresAt.LocalDateTime:T}").AsBinding());
        panel.Children.Add(expires);

        // Nothing is granted by default; the Windows owner chooses explicitly.
        var permsPanel = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var checks = new List<(DevicePermission Perm, CheckBox Cb)>();
        foreach (var (perm, ru, en) in PermissionOptions)
        {
            var cb = new CheckBox { FontSize = 12, Margin = new Thickness(0, 0, 12, 4) };
            cb.SetBinding(CheckBox.ContentProperty, new TrExtension(ru, en).AsBinding());
            permsPanel.Children.Add(cb);
            checks.Add((perm, cb));
        }
        var desktop = checks.Single(item => item.Perm == DevicePermission.DesktopControl).Cb;
        var keyboard = checks.Single(item => item.Perm == DevicePermission.DesktopKeyboard).Cb;
        keyboard.IsEnabled = false;
        desktop.Checked += (_, _) => keyboard.IsEnabled = true;
        desktop.Unchecked += (_, _) => { keyboard.IsChecked = false; keyboard.IsEnabled = false; };
        panel.Children.Add(permsPanel);

        var errorText = new TextBlock
        {
            Style = (Style)FindResource("SecondaryText"),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 0),
        };
        errorText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        panel.Children.Add(errorText);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var approveBtn = new Button { Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(14, 6, 14, 6) };
        var rejectBtn = new Button { Style = (Style)FindResource("SecondaryButton"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        approveBtn.SetBinding(Button.ContentProperty, new TrExtension("Разрешить", "Allow").AsBinding());
        rejectBtn.SetBinding(Button.ContentProperty, new TrExtension("Отклонить", "Reject").AsBinding());
        approveBtn.Click += async (_, _) =>
        {
            var granted = new DevicePermissions();
            foreach (var (perm, cb) in checks) if (cb.IsChecked == true) granted.Grant(perm);
            await ApproveAsync(request.Id, granted, card, approveBtn, rejectBtn, errorText);
        };
        rejectBtn.Click += async (_, _) => await RejectAsync(request.Id, card, approveBtn, rejectBtn, errorText);
        buttons.Children.Add(approveBtn);
        buttons.Children.Add(rejectBtn);
        panel.Children.Add(buttons);

        card.Child = panel;
        RequestsPanel.Children.Add(card);
        _requestCards[request.Id] = card;
    }

    private async Task ApproveAsync(string requestId, DevicePermissions permissions, Border card,
        Button approveBtn, Button rejectBtn, TextBlock errorText)
    {
        approveBtn.IsEnabled = false;
        rejectBtn.IsEnabled = false;
        errorText.Visibility = Visibility.Collapsed;
        try
        {
            var device = await _pairing.ApproveRequestAsync(requestId, permissions);
            if (device is null)
            {
                errorText.Text = T("Заявка недействительна или истекла. Обновите список и создайте новое приглашение.",
                    "This request is invalid or expired. Refresh and create a new invitation.");
                errorText.Visibility = Visibility.Visible;
                await LoadPendingRequestsAsync();
                return;
            }
            RemoveRequest(requestId);
        }
        catch
        {
            errorText.Text = T("Не удалось сохранить решение. Попробуйте ещё раз.", "Could not save your decision. Try again.");
            errorText.Visibility = Visibility.Visible;
            _pairing.WriteDiagnostic("Ошибка подтверждения заявки");
        }
        finally
        {
            if (_requestCards.ContainsKey(requestId))
            {
                approveBtn.IsEnabled = true;
                rejectBtn.IsEnabled = true;
            }
        }
    }

    private async Task RejectAsync(string requestId, Border card,
        Button approveBtn, Button rejectBtn, TextBlock errorText)
    {
        approveBtn.IsEnabled = false;
        rejectBtn.IsEnabled = false;
        errorText.Visibility = Visibility.Collapsed;
        try
        {
            await _pairing.RejectRequestAsync(requestId);
            var request = await _pairing.GetPairingRequestAsync(requestId);
            if (request?.Status == PairingRequestStatus.Rejected) RemoveRequest(requestId);
            else await LoadPendingRequestsAsync();
        }
        catch
        {
            errorText.Text = T("Не удалось отклонить заявку. Попробуйте ещё раз.", "Could not reject this request. Try again.");
            errorText.Visibility = Visibility.Visible;
            _pairing.WriteDiagnostic("Ошибка отклонения заявки");
        }
        finally
        {
            if (_requestCards.ContainsKey(requestId))
            {
                approveBtn.IsEnabled = true;
                rejectBtn.IsEnabled = true;
            }
        }
    }

    private async Task LoadPendingRequestsAsync()
    {
        try
        {
            var pending = await _pairing.GetPendingRequestsAsync();
            foreach (var request in pending) ShowRequest(request);
            var pendingIds = pending.Select(r => r.Id).ToHashSet();
            foreach (var id in _requestCards.Keys.Where(id => !pendingIds.Contains(id)).ToArray())
                RemoveRequest(id);
        }
        catch
        {
            // The next one-second tick retries; do not hide a real pending request.
        }
    }

    private void RemoveRequest(string requestId)
    {
        if (_requestCards.Remove(requestId, out var card)) RequestsPanel.Children.Remove(card);
        var request = _pending.FirstOrDefault(x => x.Id == requestId);
        if (request is not null) _pending.Remove(request);
        NoRequestsText.Visibility = _requestCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        // Closing the QR window must not erase an already submitted request.
        // The request remains in the singleton PairingService and MainWindow handles it.
        if (_createdInvite && _invite is not null) _ = _pairing.CancelInviteAsync(_invite.Id);
    }
}
