using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using Microsoft.Win32;

namespace CovenPad.Infrastructure.Windows;

public interface IStartupRegistration
{
    bool Enabled { get; set; }
}

/// <summary>Only the current Windows user, only on an explicit settings change.</summary>
public sealed class StartupRegistration : IStartupRegistration
{
    private const string KeyName = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CovenPad";
    private static string Command => $"\"{Environment.ProcessPath ?? throw new InvalidOperationException()}\"";

    public bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyName);
            return IsOurs(key?.GetValue(ValueName));
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyName);
            var current = key.GetValue(ValueName);
            if (current != null && !IsOurs(current))
                throw new InvalidOperationException("The startup entry belongs to another installation.");
            if (value) key.SetValue(ValueName, Command, RegistryValueKind.String);
            else if (current != null) key.DeleteValue(ValueName);
        }
    }

    private static bool IsOurs(object? entry) =>
        entry is string text && string.Equals(text, Command, StringComparison.OrdinalIgnoreCase);

    public static async Task SaveSettingsAsync(ISettingsRepository repository, IStartupRegistration startup, AppSettings settings)
    {
        var previous = startup.Enabled;
        var changed = previous != settings.AutoStart;
        if (changed) startup.Enabled = settings.AutoStart;
        try { await repository.SaveAsync(settings); }
        catch
        {
            if (changed) startup.Enabled = previous;
            throw;
        }
    }
}
