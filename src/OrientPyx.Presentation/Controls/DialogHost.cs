using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// Shows the current modal and keeps its card inside the window. A dialog's card declares the width it wants
/// (<c>Width</c> / <c>MinWidth</c>); on a small window or a large UI scale that can exceed the room there is, and layout
/// would then cut the card on both sides, buttons included. The declared widths are reduced to the available one here,
/// and restored when the window grows, so no dialog has to care about it. In a <see cref="Compact"/> window a large dialog
/// (wide, or as tall as the room) takes all of it; a short question stays a small card.
/// </summary>
public sealed class DialogHost : ContentControl
{
    // A dialog at least this wide or taking this share of the height is «large».
    private const double LargeWidth = 560;
    private const double LargeHeightShare = 0.8;

    // Only the card on screen is remembered: a closed dialog is not kept alive by its host.
    private Layoutable? _card;
    private (double Width, double MinWidth, double MaxWidth, double Height, double MaxHeight) _own;

    // Once large, the dialog stays so while it is open: a changing content must not make it jump between two sizes.
    private bool _large;

    protected override Type StyleKeyOverride => typeof(ContentControl);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ContentProperty || change.Property == Compact.IsCompactProperty)
            InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        FitCard(availableSize);
        var size = base.MeasureOverride(availableSize);
        if (!_large && _card is not null && Compact.GetIsCompact(this) && IsLarge(_card.DesiredSize, availableSize))
        {
            _large = true;
            FitCard(availableSize);
            size = base.MeasureOverride(availableSize);
        }
        return size;
    }

    private static bool IsLarge(Size card, Size room) =>
        card.Width >= Math.Min(LargeWidth, room.Width) || card.Height >= room.Height * LargeHeightShare;

    private void FitCard(Size room)
    {
        // The presenter creates the dialog's view on its own measure, i.e. after this one: have it do so now, or a dialog
        // that replaces another (the help over a dialog and back) would be fitted as the one before it.
        Presenter?.ApplyTemplate();

        var card = (Presenter?.Child as UserControl)?.Content as Layoutable;
        if (!ReferenceEquals(card, _card))
        {
            _card = card;
            _large = false;
            if (card is not null)
                _own = (card.Width, card.MinWidth, card.MaxWidth, card.Height, card.MaxHeight);
        }

        if (card is null || !double.IsFinite(room.Width) || !double.IsFinite(room.Height))
            return;

        var fill = _large && Compact.GetIsCompact(this);
        card.MinWidth = Math.Min(_own.MinWidth, room.Width);
        card.MaxWidth = fill ? double.PositiveInfinity : _own.MaxWidth;
        card.MaxHeight = fill ? double.PositiveInfinity : _own.MaxHeight;
        card.Width = fill ? room.Width : double.IsNaN(_own.Width) ? double.NaN : Math.Min(_own.Width, room.Width);
        card.Height = fill ? room.Height : _own.Height;
    }
}
