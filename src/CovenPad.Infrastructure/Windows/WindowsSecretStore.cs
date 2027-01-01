using System.Security.Cryptography;
using CovenPad.Core.Abstractions;

namespace CovenPad.Infrastructure.Windows;

/// <summary>
/// Local secret storage protected by Windows DPAPI (CurrentUser scope).
/// </summary>
public sealed class WindowsSecretStore
{
    private readonly string _filePath;

    public WindowsSecretStore(string filePath)
    {
        _filePath = filePath;
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
    }

    public void WriteSecret(string key, string value)
    {
        var secrets = ReadAll();
        secrets[key] = value;
        var json = System.Text.Json.JsonSerializer.Serialize(secrets);
        var plainBytes = System.Text.Encoding.UTF8.GetBytes(json);
        var protectedBytes = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_filePath, protectedBytes);
    }

    public string? ReadSecret(string key)
    {
        var secrets = ReadAll();
        return secrets.TryGetValue(key, out var value) ? value : null;
    }

    public void DeleteSecret(string key)
    {
        var secrets = ReadAll();
        secrets.Remove(key);
        WriteAll(secrets);
    }

    private Dictionary<string, string> ReadAll()
    {
        if (!File.Exists(_filePath)) return new();
        try
        {
            var protectedBytes = File.ReadAllBytes(_filePath);
            var plainBytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            var json = System.Text.Encoding.UTF8.GetString(plainBytes);
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
        }
        catch { return new(); }
    }

    private void WriteAll(Dictionary<string, string> secrets)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(secrets);
        var plainBytes = System.Text.Encoding.UTF8.GetBytes(json);
        var protectedBytes = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_filePath, protectedBytes);
    }
}
