using System.Windows.Controls;

namespace CovenPad.Desktop.Views;

public partial class MediaView : System.Windows.Controls.UserControl
{
    public MediaView()
    {
        InitializeComponent();
        Loaded += (_, _) => (DataContext as ViewModels.MediaViewModel)?.SetVisible(true);
        Unloaded += (_, _) => (DataContext as ViewModels.MediaViewModel)?.SetVisible(false);
    }
}
