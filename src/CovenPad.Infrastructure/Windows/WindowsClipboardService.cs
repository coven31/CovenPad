using Windows.ApplicationModel.DataTransfer;

namespace CovenPad.Infrastructure.Windows;

/// <summary>
/// Windows clipboard via WinRT. For best results call from an STA thread.
/// </summary>
public sealed class WindowsClipboardService
{
    public string? GetText()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text))
            {
                return content.GetTextAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch { /* clipboard busy or unavailable */ }
        return null;
    }

    public bool TrySetText(string text)
    {
        try
        {
            var dataPackage = new DataPackage();
            dataPackage.SetText(text);
            Clipboard.SetContent(dataPackage);
            Clipboard.Flush();
            return true;
        }
        catch { return false; }
    }
}
