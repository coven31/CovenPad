using CovenPad.Core.Abstractions;
using Windows.UI.Notifications;

namespace CovenPad.Infrastructure.Windows;

/// <summary>
/// Windows toast notifications. In an unpackaged desktop app toasts require
/// an registered AUMID; when unavailable this becomes a no-op (no fake success).
/// </summary>
public sealed class WindowsNotificationService : INotificationService
{
    public void ShowNotification(string title, string message)
    {
        try
        {
            var toastXml = ToastNotificationManager.GetTemplateContent(ToastTemplateType.ToastText02);
            var textNodes = toastXml.GetElementsByTagName("text");
            textNodes[0].AppendChild(toastXml.CreateTextNode(title));
            textNodes[1].AppendChild(toastXml.CreateTextNode(message));
            var toast = new ToastNotification(toastXml);
            ToastNotificationManager.CreateToastNotifier().Show(toast);
        }
        catch { /* notifications unavailable without package identity */ }
    }
}
