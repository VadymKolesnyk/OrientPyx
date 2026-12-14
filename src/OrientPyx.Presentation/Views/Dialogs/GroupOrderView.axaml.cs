using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Views.Dialogs;

/// <summary>«Змінити порядок груп»: the drag handling is the start-order editor's (<see cref="StartOrderView"/>).</summary>
public partial class GroupOrderView : UserControl
{
    // In-process drag payload: the group row being dragged (the view-model itself, never put on the OS clipboard).
    private static readonly DataFormat<GroupOrderItemViewModel> GroupFormat =
        DataFormat.CreateInProcessFormat<GroupOrderItemViewModel>("orientpyx-group-order-item");

    public GroupOrderView()
    {
        InitializeComponent();
    }

    private GroupOrderViewModel? Vm => DataContext as GroupOrderViewModel;

    private async void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { DataContext: GroupOrderItemViewModel item } row)
            return;
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
            return;
        if (Vm is not { } vm)
            return;

        var data = InProcessDragData.Create(GroupFormat, item);

        vm.BeginDrag(item);
        try
        {
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        }
        finally
        {
            vm.EndDrag();
        }
    }

    private static bool TryGetDragged(DragEventArgs e, out GroupOrderItemViewModel item)
    {
        item = e.DataTransfer.TryGetValue(GroupFormat)!;
        return item is not null;
    }

    private void OnListDragOver(object? sender, DragEventArgs e)
    {
        if (sender is not Visual surface || Vm is not { } vm || !TryGetDragged(e, out _))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        vm.SetDropIndicator(InsertionIndex(surface, e));
        e.DragEffects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnListDragLeave(object? sender, DragEventArgs e)
    {
        if (sender is not Visual surface)
            return;

        // DragLeave bubbles from inner children too; only clear when the pointer truly left the surface.
        var p = e.GetPosition(surface);
        var inside = p.X >= 0 && p.Y >= 0 && p.X <= surface.Bounds.Width && p.Y <= surface.Bounds.Height;
        if (!inside)
            Vm?.ClearDropIndicator();
    }

    private void OnListDrop(object? sender, DragEventArgs e)
    {
        if (sender is not Visual surface || Vm is not { } vm || !TryGetDragged(e, out var dragged))
            return;

        vm.MoveTo(dragged, InsertionIndex(surface, e));
        e.Handled = true;
    }

    // The index of the first realized row whose vertical midpoint is below the pointer, or the count when the pointer
    // is below them all (same math as StartOrderView).
    private int InsertionIndex(Visual surface, DragEventArgs e)
    {
        var items = Vm?.Items;
        if (items is null || items.Count == 0)
            return 0;

        var rows = surface.GetVisualDescendants()
            .OfType<Border>()
            .Where(b => b.Name == "GroupRow" && b.DataContext is GroupOrderItemViewModel)
            .ToList();

        var y = e.GetPosition(surface).Y;
        foreach (var row in rows)
        {
            var mid = row.TranslatePoint(new Point(0, row.Bounds.Height / 2), surface)?.Y;
            if (mid is { } m && y < m)
                return row.DataContext is GroupOrderItemViewModel vm ? items.IndexOf(vm) : 0;
        }
        return items.Count;
    }
}
