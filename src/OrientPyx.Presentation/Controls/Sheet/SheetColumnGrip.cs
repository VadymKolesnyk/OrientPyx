using System;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// The resize grip on a header cell's right edge: the column is as wide as it was at the press plus the way the pointer
/// has gone since, measured on the table, which stands still. Not <see cref="Thumb.DragDelta"/>: a thumb measures on
/// itself and rides the edge it moves, so moves arriving before the next layout pass were added again and again and the
/// column ran away from the pointer.
/// </summary>
internal sealed class SheetColumnGrip(SheetColumn column) : Thumb
{
    private (double Width, double X)? _start;

    // Styled as the Thumb it is (Thumb.rosterResize in Styles/SheetTable.axaml).
    protected override Type StyleKeyOverride => typeof(Thumb);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _start = (column.Width, TableX(e));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_start is { } start)
            column.Width = Math.Max(column.MinWidth, start.Width + TableX(e) - start.X);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _start = null;
        base.OnPointerReleased(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _start = null;
        base.OnPointerCaptureLost(e);
    }

    // The table's own pixels, so the interface scale (a transform above the table) is already taken out.
    private double TableX(PointerEventArgs e) => e.GetPosition(this.FindAncestorOfType<SheetTable>()).X;
}
