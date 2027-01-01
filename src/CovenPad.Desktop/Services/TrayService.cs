using System.Windows;
using CovenPad.Desktop.ViewModels;
using WinForms = System.Windows.Forms;

namespace CovenPad.Desktop.Services;

/// <summary>System tray icon via Windows Forms NotifyIcon.</summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly MainWindow _window;
    private readonly MainViewModel _viewModel;
    private bool _forceExit;

    public TrayService(MainWindow window, MainViewModel viewModel)
    {
        _window = window;
        _viewModel = viewModel;
        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = "CovenPad",
            Icon = LoadApplicationIcon(),
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) ShowWindow(); };
        var menu = new WinForms.ContextMenuStrip();
        var open = menu.Items.Add("", null, (_, _) => ShowWindow());
        var settings = menu.Items.Add("", null, (_, _) => { ShowWindow(); _viewModel.NavigateToSettingsCommand.Execute(null); });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        var exit = menu.Items.Add("", null, (_, _) => Exit());
        menu.Opening += (_, _) =>
        {
            open.Text = Language.T("Открыть CovenPad", "Open CovenPad");
            settings.Text = Language.T("Настройки", "Settings");
            exit.Text = Language.T("Выход", "Exit");
        };
        _notifyIcon.ContextMenuStrip = menu;
    }

    private static System.Drawing.Icon LoadApplicationIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Resources/CovenPad.ico", UriKind.Absolute));
            if (resource is not null)
            {
                using var stream = resource.Stream;
                return new System.Drawing.Icon(stream);
            }
        }
        catch { /* fall back to the executable icon */ }

        try
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath))
            {
                var icon = System.Drawing.Icon.ExtractAssociatedIcon(processPath);
                if (icon is not null) return icon;
            }
        }
        catch { /* use the Windows fallback below */ }

        return (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
    }

    public void ShowWindow()
    {
        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public void HideToTray() => _window.Hide();

    public void Exit()
    {
        _forceExit = true;
        _window.Close();
    }

    public bool IsForceExit => _forceExit;

    public void ShowDesktopActivity() => _notifyIcon.ShowBalloonTip(4000, Language.T("CovenPad · Рабочий стол", "CovenPad · Desktop"),
        Language.T("Подключено устройство с доступом к экрану и мыши. Отключить доступ можно в разделе «Устройства».",
            "A device is using screen and mouse access. You can turn it off in Devices."),
        WinForms.ToolTipIcon.Info);

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Icon?.Dispose();
        _notifyIcon.Dispose();
    }
}
