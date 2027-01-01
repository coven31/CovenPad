using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CovenPad.Core;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Desktop.Services;
using CovenPad.Desktop.ViewModels;
using CovenPad.Desktop.Views;
using CovenPad.Infrastructure.Windows;
using CovenPad.Server;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using UiLanguage = CovenPad.Desktop.Language;

namespace CovenPad.Desktop.Tests;

[CollectionDefinition("WPF", DisableParallelization = true)]
public sealed class WpfCollection;

[Collection("WPF")]
public sealed class WindowTests
{
    // Load the shipped WPF resources and view templates in an STA. Never start the real App, tray,
    // Kestrel, media or input services. Render only the constructed visual, never the Windows desktop.
    [Fact]
    public async Task WindowsRenderAndSettingsSwitchInPlace()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/CovenPad;component/Resources/Appearance.xaml", UriKind.Relative)
                });
                try { RenderWindows(); }
                finally
                {
                    // Shutdown posts a dispatcher callback. Process it before terminating the
                    // STA so subsequent tests cannot dispatch work to a dead application.
                    app.Shutdown();
                    Pump();
                    Assert.Null(Application.Current);
                }
                completed.SetResult();
            }
            catch (Exception ex) { completed.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static void RenderWindows()
    {
        var device = new DeviceInfo { DisplayName = "iPhone", ClientPlatform = "iOS", InstallationId = "A703F5D1",
            LastSeenAt = new DateTimeOffset(2026, 12, 31, 16, 25, 0, TimeSpan.Zero) };
        device.Permissions.Grant(DevicePermission.FileReceive);
        device.Permissions.Grant(DevicePermission.TextReceive);
        var devices = Substitute.For<IDeviceRepository>();
        devices.GetAllAsync().Returns(Task.FromResult<IReadOnlyList<DeviceInfo>>([device]));
        var transfers = Substitute.For<ITransferRepository>();
        transfers.GetActiveAsync().Returns(Task.FromResult<IReadOnlyList<TransferInfo>>([]));
        transfers.GetRecentAsync(100).Returns(Task.FromResult<IReadOnlyList<TransferInfo>>([
            new() { OriginalName = "Coastline.jpg", SizeBytes = 5242880, ReceivedBytes = 5242880,
                Direction = TransferDirection.Upload, State = TransferState.Completed },
            new() { OriginalName = "Travel notes.pdf", SizeBytes = 1363148, ReceivedBytes = 1363148,
                Direction = TransferDirection.Download, State = TransferState.Completed }
        ]));
        var media = Substitute.For<IMediaService>();
        var track = new MediaSnapshot { Title = "Ocean Light", Artist = "CovenPad Demo", ApplicationName = "Player" };
        media.GetSnapshotAsync().Returns(track);
        media.GetSessionsAsync().Returns(Task.FromResult<IReadOnlyList<MediaSnapshot>>([track]));
        var audio = Substitute.For<IAudioService>();
        audio.GetSnapshotAsync().Returns(new AudioSnapshot { MasterVolume = 42, OutputDeviceName = "Speakers" });
        audio.GetSessionsAsync().Returns(Task.FromResult<IReadOnlyList<AudioSessionInfo>>([]));
        var pairing = Substitute.For<IPairingService>();
        pairing.GetPendingRequestsAsync().Returns(Task.FromResult<IReadOnlyList<DevicePairingRequest>>([]));
        pairing.GetDiagnosticLog().Returns(Array.Empty<string>());
        var files = Substitute.For<IFileTransferService>();
        var messages = Substitute.For<ITextExchangeService>();
        messages.GetRecentAsync().Returns(Task.FromResult<IReadOnlyList<TextMessage>>([]));
        var settings = Substitute.For<ISettingsRepository>();
        settings.LoadAsync().Returns(_ => Task.FromResult(new AppSettings()));
        using var theme = new ThemeService();
        using var checker = new ReleaseChecker();
        var settingsVm = new SettingsViewModel(settings, new LocalHttpsCertificate(Path.GetTempPath()),
            Substitute.For<IStartupRegistration>(), theme, checker);
        settingsVm.Load(new AppSettings { Theme = "Dark", TransferHistoryRetentionDays = 30 });
        var provider = new ServiceCollection()
            .AddSingleton(devices).AddSingleton(transfers).AddSingleton(files).AddSingleton(pairing)
            .AddSingleton(media).AddSingleton(audio).AddSingleton(messages).AddSingleton<WindowsClipboardService>()
            .AddSingleton<CovenPadServer>().AddSingleton<DashboardViewModel>().AddSingleton<MainViewModel>()
            .AddSingleton<DevicesViewModel>().AddSingleton<TransfersViewModel>().AddSingleton<TextViewModel>()
            .AddSingleton<MediaViewModel>().AddSingleton<AudioViewModel>().AddSingleton(settingsVm).BuildServiceProvider();
        try
        {
            var main = provider.GetRequiredService<MainViewModel>();
            var dashboard = provider.GetRequiredService<DashboardViewModel>();
            main.SetServerUrl("https://192.0.2.10:47892");
            var shell = new MainWindow(main, pairing, main.ServerUrl)
            {
                ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None,
                WindowStartupLocation = WindowStartupLocation.Manual, ResizeMode = ResizeMode.NoResize,
                Left = -32000, Top = -32000, Opacity = 0, IsHitTestVisible = false, Height = 740
            };
            // Only loaded visuals receive app resource invalidations. Use an invisible, non-activating
            // test window off screen; the bitmap below is rendered directly from its content.
            shell.Show();
            Assert.Equal("CovenPad", shell.Title);
            Assert.NotNull(shell.Icon);
            var root = (Grid)shell.Content;
            root.SetResourceReference(Panel.BackgroundProperty, "BgBrush");
            var content = root.Children.OfType<ContentControl>().Single();
            foreach (var language in new[] { "ru", "en" })
            {
                main.NavigateToSettingsCommand.Execute(null);
                Render(root);
                var light = language == "en";
                settingsVm.SelectedLanguage = language;
                settingsVm.SelectedTheme = light ? "Light" : "Dark";
                settingsVm.SaveCommand.Execute(null);
                Pump();
                Assert.True(settingsVm.SaveCommand.ExecutionTask!.IsCompletedSuccessfully);
                Assert.Equal(language, UiLanguage.Current.Code);
                Assert.Equal(30, settingsVm.TransferHistoryRetentionDays);
                Assert.Equal(light ? "Light" : "Dark", settingsVm.SelectedTheme);
                main.ServerReady = true;
                main.ServerStatus = UiLanguage.ServerLabel(ServerState.Ready);
                Render(root, $"settings-{language}");
                Assert.Contains(Descendants<TextBlock>(root), t => t.Text == "CovenPad");
                Assert.Contains(Descendants<TextBlock>(content), t => t.Text == $"CovenPad {AppInfo.Version}");
                Assert.Contains(Descendants<Button>(root), b => Equals(b.Content, light ? "Save" : "Сохранить"));
                Assert.Contains(Descendants<ComboBox>(root), box => Equals(box.SelectedValue, 30));
                Assert.Equal(light, ((SolidColorBrush)Application.Current.FindResource("BgBrush")).Color.R > 200);
                Assert.Equal(light, ((SolidColorBrush)root.FindResource("BgBrush")).Color.R > 200);
                Assert.Equal(light, ((SolidColorBrush)root.Background).Color.R > 200);
                main.NavigateToDashboardCommand.Execute(null);
                main.ServerReady = dashboard.ServerReady = true;
                main.ServerStatus = dashboard.ServerStatus = UiLanguage.ServerLabel(ServerState.Ready);
                Render(root, $"home-{language}");
                Assert.Contains(Descendants<TextBlock>(content), t => t.Text == "Ocean Light");
                main.NavigateToDevicesCommand.Execute(null);
                var devicesVm = provider.GetRequiredService<DevicesViewModel>();
                devicesVm.LoadCommand.Execute(null);
                devicesVm.SelectedDevice = device;
                Render(root, $"devices-{language}");
                Assert.Contains(Descendants<Button>(content), b => Equals(b.Content, light ? "Allow desktop access" : "Разрешить рабочий стол"));
                var keyboard = Descendants<Button>(content).Single(b => Equals(b.Content, light ? "Allow keyboard" : "Разрешить клавиатуру"));
                Assert.False(keyboard.IsEnabled);
                devicesVm.SelectedDevice = null;
                device.Permissions.Grant(DevicePermission.DesktopControl);
                devicesVm.SelectedDevice = device;
                Pump();
                Assert.True(keyboard.IsEnabled);
                devicesVm.ToggleKeyboardCommand.Execute(device);
                Pump();
                Assert.True(devicesVm.ToggleKeyboardCommand.ExecutionTask!.IsCompletedSuccessfully);
                _ = pairing.Received().SetKeyboardAccessAsync(device.Id, true);
                device.Permissions.Revoke(DevicePermission.DesktopControl);
                main.NavigateToMediaCommand.Execute(null);
                Render(root);
                main.NavigateToAudioCommand.Execute(null);
                Render(root);
                main.NavigateToTextCommand.Execute(null);
                Render(root);
                main.NavigateToTransfersCommand.Execute(null);
                Render(root);
                var outbox = provider.GetRequiredService<TransfersViewModel>();
                outbox.LoadCommand.Execute(null);
                var drop = new DataObject(DataFormats.FileDrop, new[] { @"C:\Demo\First.pdf", @"C:\Demo\Second.mov" });
                Assert.True(TransfersView.AcceptsDrop(outbox, drop, DragDropEffects.Copy));
                Assert.False(TransfersView.AcceptsDrop(outbox, drop, DragDropEffects.Move));
                Assert.False(TransfersView.AcceptsDrop(outbox, new DataObject(DataFormats.Text, "sample"), DragDropEffects.Copy));
                outbox.SelectedDevice = null;
                Assert.False(TransfersView.AcceptsDrop(outbox, drop, DragDropEffects.Copy));
                outbox.SelectedDevice = device;
                var copying = new PendingFile(device, @"C:\Demo\Road trip.mov")
                    { Length = 512 * 1024 * 1024, StartedAt = 1000, Started = true };
                copying.Update(192 * 1024 * 1024, 4000);
                outbox.Queue.Items.Add(copying);
                outbox.Queue.Items.Add(new PendingFile(device, @"C:\Demo\Photos.zip"));
                var incoming = new TransferInfo { OriginalName = "IMG_2048.MOV", SizeBytes = 160 * 1024 * 1024,
                    Direction = TransferDirection.Upload, State = TransferState.Uploading };
                var now = Environment.TickCount64;
                var receiving = new TransferRow(incoming, now - 4000);
                incoming.ReceivedBytes = 100 * 1024 * 1024;
                receiving.Update(incoming, now);
                outbox.TransfersList.Insert(0, receiving);
                Render(root, $"files-{language}");
                Assert.Contains(Descendants<TextBlock>(content), t => t.Text.Contains(light ? "64 MiB/s" : "64 МиБ/с"));
                Assert.Contains(Descendants<TextBlock>(content), t => t.Text.Contains(light ? "25 MiB/s" : "25 МиБ/с"));
                pairing.DeviceRevoked += Raise.Event<Action<string>>(device.Id);
                Pump();
                Assert.Empty(outbox.Queue.Items);
                Assert.Null(outbox.SelectedDevice);
                Assert.False(outbox.AddFiles(device, [@"C:\Demo\Photos.zip"]));
                var dialog = new DeviceNameDialog(device.DisplayName);
                Assert.Equal(light ? "Rename device" : "Переименование устройства", dialog.Title);
                dialog.Close();
                var approve = new PairingWindow(pairing, main.ServerUrl, createInvite: false);
                approve.ShowRequest(new DevicePairingRequest { DeviceName = "iPhone" });
                Assert.Equal(light ? "Approve device" : "Подтверждение устройства", approve.Title);
                var checks = FindChecks((DependencyObject)approve.Content).ToArray();
                Assert.Equal(11, checks.Length);
                Assert.All(checks, cb => Assert.False(cb.IsChecked));
                var screenAccess = checks.Single(cb => cb.Content.ToString()!.StartsWith(light ? "Screen and mouse" : "Экран и мышь"));
                var keyboardAccess = checks.Single(cb => cb.Content.ToString()!.StartsWith(light ? "Type in" : "Ввод с клавиатуры"));
                Assert.False(keyboardAccess.IsEnabled);
                screenAccess.IsChecked = true;
                Assert.True(keyboardAccess.IsEnabled);
                keyboardAccess.IsChecked = true;
                screenAccess.IsChecked = false;
                Assert.False(keyboardAccess.IsChecked);
                Assert.False(keyboardAccess.IsEnabled);
                approve.Close();
            }
            shell.Close();
        }
        finally
        {
            UiLanguage.Current.Apply("ru");
            provider.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static IEnumerable<CheckBox> FindChecks(DependencyObject node)
    {
        if (node is CheckBox box) yield return box;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var check in FindChecks(child)) yield return check;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result) yield return result;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Render(FrameworkElement root, string? name = null)
    {
        var size = new Size(1180, 740);
        Pump();
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        Pump();
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1180, 740, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        if (name == null || Environment.GetEnvironmentVariable("COVENPAD_SCREENSHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(dir, "windows-" + name + ".png"));
        encoder.Save(stream);
    }
}
