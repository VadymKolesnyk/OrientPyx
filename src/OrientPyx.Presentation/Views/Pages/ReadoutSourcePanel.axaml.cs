using Avalonia;
using Avalonia.Controls;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Shared;

namespace OrientPyx.Presentation.Views.Pages;

/// <summary>«Джерело зчитки» (file / USB station) — shared by the finish, «Чіпи» and the chip-scanning dialog.</summary>
public partial class ReadoutSourcePanel : UserControl
{
    public ReadoutSourcePanel()
    {
        InitializeComponent();
    }

    // Re-read the saved choice, «Тип відмітки» and the ports each time the panel appears (a Settings change, a
    // station plugged in meanwhile).
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is ReadoutSourceViewModel vm)
            vm.LoadAsync().Forget();
    }
}
