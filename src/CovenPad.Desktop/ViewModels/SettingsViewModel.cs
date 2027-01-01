using System.Diagnostics;
using System.Net;
using System.Net.Http;
using CovenPad.Core;
using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Core.Validation;
using CovenPad.Desktop.Services;
using CovenPad.Infrastructure.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static CovenPad.Desktop.Language;

namespace CovenPad.Desktop.ViewModels;

public sealed class PreferenceOption<TValue>(TValue key, string ru, string en) : ObservableObject
{
    public TValue Key { get; } = key;
    public string Value => T(ru, en);
    internal void Refresh() => OnPropertyChanged(nameof(Value));
}

public partial class SettingsViewModel(ISettingsRepository settings, LocalHttpsCertificate certificates,
    IStartupRegistration startup, ThemeService themes, ReleaseChecker checker) : ObservableObject
{
    public bool SavedMinimizeToTray { get; private set; } = true;
    public string Version => $"{AppInfo.ApplicationName} {AppInfo.Version}";
    public IReadOnlyDictionary<string, string> Languages { get; } =
        new Dictionary<string, string> { ["ru"] = "Русский", ["en"] = "English" };
    public IReadOnlyList<PreferenceOption<string>> Themes { get; } =
    [
        new("System", "Как в Windows", "Use Windows setting"),
        new("Dark", "Тёмная", "Dark"), new("Light", "Светлая", "Light")
    ];
    public IReadOnlyList<PreferenceOption<int>> RetentionOptions { get; } =
    [
        new(0, "Не очищать автоматически", "Keep until cleared"), new(7, "Через 7 дней", "After 7 days"),
        new(30, "Через 30 дней", "After 30 days"), new(90, "Через 90 дней", "After 90 days")
    ];

    [ObservableProperty] private string _port = AppInfo.DefaultPort.ToString();
    [ObservableProperty] private bool _minimizeToTray = true;
    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _saveTextHistory;
    [ObservableProperty] private bool _useHttps;
    [ObservableProperty] private int _transferHistoryRetentionDays;
    [ObservableProperty] private string _selectedLanguage = "ru";
    [ObservableProperty] private string _selectedTheme = "System";
    [ObservableProperty] private string _certificateInfo = "";
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private string _updateMessage = "";

    public void Load(AppSettings s)
    {
        Port = s.Port.ToString();
        SavedMinimizeToTray = MinimizeToTray = s.MinimizeToTray;
        // Use the effective Windows state and wait for an explicit choice.
        try { AutoStart = startup.Enabled; }
        catch { StatusMessage = T("Не удалось проверить автозапуск Windows.", "Could not check the Windows startup setting."); }
        SaveTextHistory = s.SaveTextHistory;
        TransferHistoryRetentionDays = RetentionOptions.Any(x => x.Key == s.TransferHistoryRetentionDays) ? s.TransferHistoryRetentionDays : 0;
        UseHttps = s.HttpsConfigured;
        SelectedLanguage = s.Language == "en" ? "en" : "ru";
        SelectedTheme = s.Theme is "Dark" or "Light" ? s.Theme : "System";
    }

    [RelayCommand]
    private async Task CheckUpdatesAsync(CancellationToken ct)
    {
        UpdateMessage = T("Проверяем GitHub Releases…", "Checking GitHub Releases…");
        try
        {
            var latest = await checker.CheckAsync(ct);
            UpdateMessage = latest.IsNewer
                ? T($"Доступна версия {latest.Version}.", $"Version {latest.Version} is available.")
                : T($"Установлена актуальная версия. Последний релиз: {latest.Version}.",
                    $"You’re up to date. Latest release: {latest.Version}.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            UpdateMessage = T("GitHub ограничил запросы. Повторите позже.", "GitHub is limiting requests. Please try again later.");
        }
        catch { UpdateMessage = T("Не удалось проверить обновления. Откройте страницу релиза или повторите позже.",
            "Could not check for updates. Open the release page or try again later."); }
    }

    [RelayCommand]
    private void OpenRelease()
    {
        try { Process.Start(new ProcessStartInfo(ReleaseChecker.Releases) { UseShellExecute = true })?.Dispose(); }
        catch { UpdateMessage = ReleaseChecker.Releases; }
    }

    [RelayCommand]
    private async Task ExportCertificateAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "CovenPad.cer", Filter = T("Открытый сертификат (*.cer)|*.cer", "Public certificate (*.cer)|*.cer")
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            using var certificate = await Task.Run(certificates.GetOrCreate);
            var bytes = await System.IO.File.ReadAllBytesAsync(certificates.PublicCertificatePath);
            await System.IO.File.WriteAllBytesAsync(dialog.FileName, bytes);
            var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            CertificateInfo = T($"Сертификат для {certificates.Address} сохранён.", $"Certificate saved for {certificates.Address}.")
                + $" SHA-256: {fingerprint}";
        }
        catch { CertificateInfo = T("Не удалось сохранить сертификат.", "Could not save the certificate."); }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!int.TryParse(Port, out var port) || !SettingsValidator.ValidatePort(port).Ok)
        {
            StatusMessage = T("Порт должен быть целым числом от 1024 до 65535.", "Enter a port number from 1024 to 65535.");
            return;
        }
        try
        {
            var s = await settings.LoadAsync();
            var restart = s.Port != port || s.HttpsConfigured != UseHttps;
            s.Port = port;
            s.MinimizeToTray = MinimizeToTray;
            s.AutoStart = AutoStart;
            s.SaveTextHistory = SaveTextHistory;
            s.TransferHistoryRetentionDays = TransferHistoryRetentionDays;
            s.Language = SelectedLanguage == "en" ? "en" : "ru";
            s.Theme = SelectedTheme is "Dark" or "Light" ? SelectedTheme : "System";
            s.UseHttps = UseHttps;
            if (s.UseHttps)
            {
                using var certificate = await Task.Run(certificates.GetOrCreate);
                s.HttpsCertificateThumbprint = certificate.Thumbprint;
            }
            await StartupRegistration.SaveSettingsAsync(settings, startup, s);
            SavedMinimizeToTray = s.MinimizeToTray;
            themes.Apply(s.Theme);
            if (Current.Code != s.Language)
            {
                Current.Apply(s.Language);
                foreach (var option in Themes) option.Refresh();
                foreach (var option in RetentionOptions) option.Refresh();
                UpdateMessage = "";
                CertificateInfo = "";
            }
            StatusMessage = restart
                ? T("Сохранено. Перезапустите CovenPad через «Выход» в трее.", "Saved. Select Exit in the tray, then reopen CovenPad.")
                : T("Настройки сохранены.", "Settings saved.");
        }
        catch { StatusMessage = T("Не удалось сохранить настройки.", "Could not save settings."); }
    }
}
