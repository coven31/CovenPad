namespace CovenPad.Desktop.Views;

public partial class TextView : System.Windows.Controls.UserControl
{
    public TextView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is ViewModels.TextViewModel vm && vm.LoadCommand.CanExecute(null))
                vm.LoadCommand.Execute(null);
        };
    }
}
