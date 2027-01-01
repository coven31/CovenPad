using System.Windows;
using System.Windows.Controls;

namespace CovenPad.Desktop.Views;

public partial class DeviceNameDialog : Window
{
    public string? DeviceName { get; private set; }

    public DeviceNameDialog(string currentName)
    {
        InitializeComponent();
        DeviceNameTextBox.Text = currentName;
        Loaded += (_, _) =>
        {
            DeviceNameTextBox.Focus();
            DeviceNameTextBox.SelectAll();
        };
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var name = DeviceNameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            System.Windows.MessageBox.Show(this, Desktop.Language.T("Введите название устройства.", "Enter a device name."), "CovenPad",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DeviceName = name;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
