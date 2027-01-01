using System.Windows;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace CovenPad.Desktop.Services;

public sealed class ThemeService : IDisposable
{
    private ResourceDictionary? _light;
    private string _mode = "System";
    private bool _subscribed;

    public void Apply(string? mode)
    {
        _mode = mode is "Dark" or "Light" ? mode : "System";
        if (System.Windows.Application.Current is null) return;
        if (!_subscribed)
        {
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            _subscribed = true;
        }
        UpdatePalette();
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (_mode == "System") System.Windows.Application.Current?.Dispatcher.BeginInvoke(UpdatePalette);
    }

    private void UpdatePalette()
    {
        if (System.Windows.Application.Current is not { } app) return;
        var dictionaries = app.Resources.MergedDictionaries;
        var light = _mode == "Light" || (_mode == "System" && IsSystemLight());
        if (light && _light == null)
        {
            _light = new ResourceDictionary { Source = new Uri("/CovenPad;component/Resources/Light.xaml", UriKind.Relative) };
            dictionaries.Add(_light);
        }
        else if (!light && _light != null)
        {
            dictionaries.Remove(_light);
            _light = null;
        }
    }

    private static bool IsSystemLight()
    {
        try
        {
            var color = new UISettings().GetColorValue(UIColorType.Background);
            return color.R + color.G + color.B > 3 * 127;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        if (_subscribed) SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        _subscribed = false;
    }
}
