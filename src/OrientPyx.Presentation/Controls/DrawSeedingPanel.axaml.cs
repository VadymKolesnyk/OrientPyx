using Avalonia.Controls;

namespace OrientPyx.Presentation.Controls;

/// <summary>The seeding / handicap strip shared by the two draw pages; its DataContext is a <c>DrawSeedingViewModel</c>.</summary>
public partial class DrawSeedingPanel : UserControl
{
    public DrawSeedingPanel() => InitializeComponent();
}
