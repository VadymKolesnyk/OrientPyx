using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// A sheet header's name. Ends a cut name with «…» while its slot can spare the room, and below
/// <see cref="EllipsisMinWidth"/> just clips it: in a narrow column the «…» would take most of the few letters that
/// fit («Опл…» where «Оплач» fits). The full name stays in the header's tooltip either way.
/// </summary>
internal sealed class SheetHeaderLabel : TextBlock
{
    /// <summary>The narrowest label slot (px) that still ends a cut name with «…».</summary>
    public const double EllipsisMinWidth = 80;

    public SheetHeaderLabel()
    {
        ClipToBounds = true;
        TextTrimming = TextTrimming.CharacterEllipsis;
    }

    // Styled as a plain TextBlock: the app's TextBlock styles match by type.
    protected override Type StyleKeyOverride => typeof(TextBlock);

    // The slot is the column's width less the sort button, so it does not depend on the trimming chosen here
    // (a resize re-measures with the new slot). Set before the base measure builds the text layout with it.
    protected override Size MeasureOverride(Size availableSize)
    {
        var trimming = availableSize.Width < EllipsisMinWidth ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        if (TextTrimming != trimming)
            TextTrimming = trimming;
        return base.MeasureOverride(availableSize);
    }
}
