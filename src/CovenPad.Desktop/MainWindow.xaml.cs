using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Desktop.ViewModels;
using CovenPad.Desktop.Views;

namespace CovenPad.Desktop;

public partial class MainWindow : System.Windows.Window
{
    private readonly IPairingService _pairing;
    private readonly string _serverUrl;
    private PairingWindow? _pairingWindow;
    private PairingWindow? _confirmationWindow;

    public MainWindow(MainViewModel viewModel, IPairingService pairing, string serverUrl)
    {
        InitializeComponent();
        DataContext = viewModel;
        _pairing = pairing;
        _serverUrl = serverUrl;

        // This subscription lives for the whole main window, not only while QR is open.
        _pairing.RequestPending += OnPairingRequestPending;
        Closed += OnMainWindowClosed;
    }

    private void OnAddDeviceClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_pairingWindow?.IsVisible == true)
        {
            _pairingWindow.Activate();
            return;
        }

        var dialog = new PairingWindow(_pairing, _serverUrl) { Owner = this };
        _pairingWindow = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_pairingWindow, dialog)) _pairingWindow = null;
        };
        // Non-modal: Devices and Diagnostics remain usable while the QR is displayed.
        dialog.Show();
    }

    private void OnPairingRequestPending(DevicePairingRequest request)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(() => OnPairingRequestPending(request));
            return;
        }

        if (_pairingWindow?.IsVisible == true)
        {
            _pairingWindow.ShowRequest(request);
            return;
        }
        if (_confirmationWindow?.IsVisible == true)
        {
            _confirmationWindow.ShowRequest(request);
            return;
        }

        // QR was closed: show a separate owner-confirmation window.
        var confirmation = new PairingWindow(_pairing, _serverUrl, createInvite: false)
        {
            Owner = IsVisible ? this : null,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
        };
        _confirmationWindow = confirmation;
        confirmation.Closed += (_, _) =>
        {
            if (ReferenceEquals(_confirmationWindow, confirmation)) _confirmationWindow = null;
        };
        confirmation.ShowRequest(request);
        confirmation.Show();
        confirmation.Activate();
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        _pairing.RequestPending -= OnPairingRequestPending;
    }
}
