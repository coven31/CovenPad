using CovenPad.Core;

namespace CovenPad.Server;

public enum ServerState
{
    Stopped,
    Starting,
    Ready,
    ConfigurationRequired,
    PortInUse,
    NetworkUnavailable,
    CertificateError,
    Failed,
    Stopping
}

public sealed class ServerOptions
{
    public string? LocalIp { get; set; }
    /// <summary>On 127.0.0.1, pass zero to have StartAsync fill in the OS-assigned port.</summary>
    public int Port { get; set; } = AppInfo.DefaultPort;
    public bool UseHttps { get; set; } = false; // dev: http on localhost; https requires cert
    public System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate { get; set; }
    public string WebRootPath { get; set; } = "wwwroot";
    public string ApplicationName { get; set; } = AppInfo.ApplicationName;
    public string Version { get; set; } = AppInfo.Version;
    // Directory for ASP.NET Core Data Protection key ring (must be stable across restarts
    // so existing session cookies remain valid).
    public string DataProtectionKeysPath { get; set; } = string.Empty;
}
