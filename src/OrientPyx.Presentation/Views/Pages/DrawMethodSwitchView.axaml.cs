using Avalonia.Controls;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Views.Pages;

public partial class DrawMethodSwitchView : UserControl
{
    public DrawMethodSwitchView() => InitializeComponent();

    // Equal to the shown page's tab = the binding's own change, nothing to open.
    private void OnTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is DrawMethodSwitchViewModel vm && IsLoaded && Tabs.SelectedIndex >= 0
            && Tabs.SelectedIndex != vm.TabIndex)
            vm.ShowCommand.Execute((StartDrawWay)Tabs.SelectedIndex);
    }
}
