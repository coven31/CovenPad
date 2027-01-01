namespace CovenPad.Core;

/// <summary>Single source of truth for the application version.</summary>
public static class AppInfo
{
    public static string Version { get; } = typeof(AppInfo).Assembly.GetName().Version!.ToString(3);
    public const string ApplicationName = "CovenPad";
    public const int DefaultPort = 47892;
}
