using System.Windows.Controls;

namespace CovenPad.Desktop.Views;

public partial class DevicesView : System.Windows.Controls.UserControl
{
    public DevicesView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is ViewModels.DevicesViewModel vm && vm.LoadCommand.CanExecute(null))
                vm.LoadCommand.Execute(null);
        };
    }
}
