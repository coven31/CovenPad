using System.Windows.Controls;

namespace CovenPad.Desktop.Views;

public partial class AudioView : System.Windows.Controls.UserControl
{
    public AudioView()
    {
        InitializeComponent();
        Loaded += (_, _) => (DataContext as ViewModels.AudioViewModel)?.SetVisible(true);
        Unloaded += (_, _) => (DataContext as ViewModels.AudioViewModel)?.SetVisible(false);
    }
}
