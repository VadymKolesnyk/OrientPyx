using Avalonia;
using Avalonia.Controls;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// A button caption with a short form for a narrow window («Додати учасника» → «Додати»); the full one is then its tooltip.
/// </summary>
public sealed class ShortLabel : TextBlock
{
    public static readonly StyledProperty<string?> FullProperty =
        AvaloniaProperty.Register<ShortLabel, string?>(nameof(Full));

    public static readonly StyledProperty<string?> ShortProperty =
        AvaloniaProperty.Register<ShortLabel, string?>(nameof(Short));

    public string? Full
    {
        get => GetValue(FullProperty);
        set => SetValue(FullProperty, value);
    }

    public string? Short
    {
        get => GetValue(ShortProperty);
        set => SetValue(ShortProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != FullProperty && change.Property != ShortProperty && change.Property != Compact.IsNarrowProperty)
            return;
        var isShort = Compact.GetIsNarrow(this) && !string.IsNullOrEmpty(Short);
        Text = isShort ? Short : Full;
        ToolTip.SetTip(this, isShort ? Full : null);
    }
}
