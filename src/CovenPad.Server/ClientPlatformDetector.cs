namespace CovenPad.Server;

/// <summary>Builds a short, non-identifying browser/platform label from a User-Agent.</summary>
public static class ClientPlatformDetector
{
    public static string? Detect(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return null;

        var device = userAgent.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ? "iPhone"
            : userAgent.Contains("iPad", StringComparison.OrdinalIgnoreCase) ? "iPad"
            : userAgent.Contains("Android", StringComparison.OrdinalIgnoreCase) ? "Android"
            : userAgent.Contains("Windows", StringComparison.OrdinalIgnoreCase) ? "Windows"
            : userAgent.Contains("Mac OS", StringComparison.OrdinalIgnoreCase) || userAgent.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) ? "macOS"
            : userAgent.Contains("Linux", StringComparison.OrdinalIgnoreCase) ? "Linux"
            : "Browser";

        var browser = userAgent.Contains("Edg", StringComparison.OrdinalIgnoreCase) ? "Edge"
            : userAgent.Contains("CriOS", StringComparison.OrdinalIgnoreCase)
                || userAgent.Contains("Chrome", StringComparison.OrdinalIgnoreCase)
                || userAgent.Contains("Chromium", StringComparison.OrdinalIgnoreCase) ? "Chrome"
            : userAgent.Contains("FxiOS", StringComparison.OrdinalIgnoreCase)
                || userAgent.Contains("Firefox", StringComparison.OrdinalIgnoreCase) ? "Firefox"
            : userAgent.Contains("Safari", StringComparison.OrdinalIgnoreCase) ? "Safari"
            : "Browser";

        return $"{device} · {browser}";
    }
}
