using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Views.Dialogs;

public partial class FinishReadoutEditView : UserControl
{
    public FinishReadoutEditView()
    {
        InitializeComponent();
    }

    // The new punch is appended by the command, which runs after Click: once it is laid out, its code box takes the
    // focus (which scrolls to it too).
    private void OnAddPunchClick(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() =>
        PunchList.ContainerFromIndex(PunchList.ItemCount - 1)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus(),
        DispatcherPriority.Background);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is FinishReadoutEditViewModel vm)
        {
            vm.CancelCommand.Execute(null);
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }
}
