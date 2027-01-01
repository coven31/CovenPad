using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace CovenPad.Infrastructure.Windows;

/// <summary>
/// Resolves human-readable display names for audio sessions. Never exposes raw
/// SessionIdentifier/GUIDs, device paths, or system indirect resource strings
/// (@%SystemRoot%\... ) to the client.
/// </summary>
public static class AudioSessionDisplayResolver
{
    public const string SystemSoundsName = "Системные звуки";
    public const string UnknownAppName = "Приложение без названия";

    public static string ResolveDisplayName(AudioSessionControl session)
    {
        try
        {
            if (session.IsSystemSoundsSession) return SystemSoundsName;
        }
        catch { /* not supported on this Windows version */ }

        // Prefer a clean user-facing DisplayName when Windows provides one.
        string? displayName = null;
        try { displayName = session.DisplayName; } catch { }
        if (IsUsableDisplayName(displayName)) return displayName!;

        // Resolve the owning process name via the session's process id.
        try
        {
            var pid = session.GetProcessID;
            if (pid > 0 && pid <= int.MaxValue)
            {
                using var proc = Process.GetProcessById((int)pid);
                var productName = GetProductName(proc);
                if (!string.IsNullOrWhiteSpace(productName)) return productName;
                if (!string.IsNullOrWhiteSpace(proc.ProcessName)) return proc.ProcessName;
            }
        }
        catch { /* process gone or access denied */ }

        return UnknownAppName;
    }

    private static bool IsUsableDisplayName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.StartsWith("@%")) return false;                       // system resource string
        if (name.StartsWith("{")) return false;                        // GUID
        if (name.Contains("\\Device\\") || name.Contains("HarddiskVolume", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static string? GetProductName(Process proc)
    {
        try
        {
            var fileName = proc.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            var info = FileVersionInfo.GetVersionInfo(fileName);
            if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName;
            if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription;
        }
        catch { /* access denied / no module */ }
        return null;
    }
}
