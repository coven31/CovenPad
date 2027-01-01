using System.Windows;
using System.Windows.Threading;
using CovenPad.Desktop.ViewModels;
using static CovenPad.Desktop.Language;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;

namespace CovenPad.Desktop.Views;

public partial class TransfersView : System.Windows.Controls.UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    public TransfersView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) =>
        {
            if (DataContext is not TransfersViewModel vm) return;
            var now = Environment.TickCount64;
            foreach (var item in vm.TransfersList) item.ExpireSpeed(now);
        };
        Loaded += (_, _) =>
        {
            if (DataContext is TransfersViewModel vm && vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    internal static bool AcceptsDrop(TransfersViewModel vm, System.Windows.IDataObject data, DragDropEffects allowed) =>
        (allowed & DragDropEffects.Copy) != 0 && vm.CanPublish() && data.GetDataPresent(DataFormats.FileDrop, false);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var accept = DataContext is TransfersViewModel vm && AcceptsDrop(vm, e.Data, e.AllowedEffects);
        e.Effects = accept ? DragDropEffects.Copy : DragDropEffects.None;
        DropArea.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, accept ? "AccentLightBrush" : "BorderBrush");
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropArea.ClearValue(System.Windows.Controls.Border.BorderBrushProperty);

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropArea.ClearValue(System.Windows.Controls.Border.BorderBrushProperty);
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (DataContext is not TransfersViewModel vm || vm.SelectedDevice is not { } target) return;
        try
        {
            if (!AcceptsDrop(vm, e.Data, e.AllowedEffects) ||
                e.Data.GetData(DataFormats.FileDrop, false) is not string[] { Length: > 0 } paths) return;
            var answer = System.Windows.MessageBox.Show(Window.GetWindow(this),
                T($"Подготовить файлы для «{target.DisplayName}»? Количество: {paths.Length}.",
                  $"Prepare {paths.Length} file(s) for “{target.DisplayName}”?"),
                T("Отправка файлов", "Send files"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
            if (vm.AddFiles(target, paths)) e.Effects = DragDropEffects.Copy;
        }
        catch { vm.StatusMessage = T("Не удалось добавить файлы. Попробуйте выбрать их кнопкой.", "Could not add files. Try the file picker."); }
    }
}
