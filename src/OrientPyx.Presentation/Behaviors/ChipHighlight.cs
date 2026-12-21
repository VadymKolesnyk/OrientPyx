using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Behaviors;

/// <summary>
/// Attached behaviour that renders a chip-number cell bold + red when the number is NOT in the
/// competition's rental-chip database, so an organiser instantly spots a non-rental chip. It wires onto
/// both the editing <see cref="TextBox"/> and the resting text of a lazy chip cell (or a <see cref="TextBlock"/>),
/// re-evaluating whenever the text changes or the shared <see cref="RentalChipRegistry"/> changes (e.g.
/// after a rental toggle) so it always reflects the current database without a page reload.
///
/// This behaviour is highlight-only. Toggling a chip's rental status is a <b>table</b> concern: the
/// chip column is flagged <see cref="Controls.SheetColumn.RentalChipColumn"/> and the table's right-click
/// menu (which owns the rental registry and toggle command) appends the "mark (non-)rental" item to its
/// default filter menu — so there is one cell context menu, not a competing chip-specific one.
/// </summary>
public static class ChipHighlight
{
    /// <summary>The shared rental-chip set the editor checks against. Setting it wires the behaviour.</summary>
    public static readonly AttachedProperty<RentalChipRegistry?> RegistryProperty =
        AvaloniaProperty.RegisterAttached<TextBox, RentalChipRegistry?>("Registry", typeof(ChipHighlight));

    public static void SetRegistry(TextBox box, RentalChipRegistry? value) => box.SetValue(RegistryProperty, value);
    public static RentalChipRegistry? GetRegistry(TextBox box) => box.GetValue(RegistryProperty);

    /// <summary>
    /// The same rental-chip set, but for read-only text — a <see cref="TextBlock"/>, or a resting lazy chip
    /// cell, which draws its text itself. Bold-reds the text when it is not a rental chip. Setting it wires
    /// the behaviour.
    /// </summary>
    public static readonly AttachedProperty<RentalChipRegistry?> LabelRegistryProperty =
        AvaloniaProperty.RegisterAttached<Control, RentalChipRegistry?>("LabelRegistry", typeof(ChipHighlight));

    public static void SetLabelRegistry(Control label, RentalChipRegistry? value) => label.SetValue(LabelRegistryProperty, value);
    public static RentalChipRegistry? GetLabelRegistry(Control label) => label.GetValue(LabelRegistryProperty);

    // The brush used for a non-rental chip; bold weight is applied alongside it.
    private static readonly IBrush NonRentalBrush = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));

    static ChipHighlight()
    {
        RegistryProperty.Changed.AddClassHandler<TextBox>((box, e) => Attach(box, e.NewValue as RentalChipRegistry));
        LabelRegistryProperty.Changed.AddClassHandler<Control>((label, e) => AttachLabel(label, e.NewValue as RentalChipRegistry));
    }

    // ── Resting label
    private static void AttachLabel(Control label, RentalChipRegistry? registry)
    {
        label.PropertyChanged -= OnLabelTextChanged;
        if (label.GetValue(LabelSubscriptionProperty) is { } prev)
            prev.Dispose();
        label.SetValue(LabelSubscriptionProperty, null);

        if (registry is null)
            return;

        label.PropertyChanged += OnLabelTextChanged;
        label.SetValue(LabelSubscriptionProperty, new Subscription(label, registry, () => ApplyLabel(label, registry)));

        ApplyLabel(label, registry);
    }

    private static void OnLabelTextChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is Control label && (e.Property == TextBlock.TextProperty || e.Property == LazyEditCell.TextProperty))
            ApplyLabel(label, GetLabelRegistry(label));
    }

    private static void ApplyLabel(Control label, RentalChipRegistry? registry)
    {
        switch (label)
        {
            case TextBlock block:
                if (registry is not null && registry.IsNonRental(block.Text))
                {
                    block.Foreground = NonRentalBrush;
                    block.FontWeight = FontWeight.Bold;
                }
                else
                {
                    block.ClearValue(TextBlock.ForegroundProperty);
                    block.ClearValue(TextBlock.FontWeightProperty);
                }
                break;
            case LazyEditCell cell:
                if (registry is not null && registry.IsNonRental(cell.Text))
                {
                    cell.TextBrush = NonRentalBrush;
                    cell.TextWeight = FontWeight.Bold;
                }
                else
                {
                    cell.ClearValue(LazyEditCell.TextBrushProperty);
                    cell.ClearValue(LazyEditCell.TextWeightProperty);
                }
                break;
        }
    }

    private static readonly AttachedProperty<Subscription?> LabelSubscriptionProperty =
        AvaloniaProperty.RegisterAttached<Control, Subscription?>("LabelSubscription", typeof(ChipHighlight));

    // ── Editing TextBox
    private static void Attach(TextBox box, RentalChipRegistry? registry)
    {
        // Detach first so a re-template / re-bind stays idempotent (cells are recycled on rebuild).
        box.PropertyChanged -= OnBoxTextChanged;

        // Drop any previous registry subscription stored on the box.
        if (box.GetValue(SubscriptionProperty) is { } prev)
            prev.Dispose();
        box.SetValue(SubscriptionProperty, null);

        if (registry is null)
            return;

        box.PropertyChanged += OnBoxTextChanged;
        box.SetValue(SubscriptionProperty, new Subscription(box, registry, () => Apply(box, registry)));

        Apply(box, registry);
    }

    private static void OnBoxTextChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty && sender is TextBox box)
            Apply(box, GetRegistry(box));
    }

    private static void Apply(TextBox box, RentalChipRegistry? registry)
    {
        var nonRental = registry is not null && registry.IsNonRental(box.Text);
        if (nonRental)
        {
            box.Foreground = NonRentalBrush;
            box.FontWeight = FontWeight.Bold;
        }
        else
        {
            box.ClearValue(TemplatedControl.ForegroundProperty);
            box.ClearValue(TemplatedControl.FontWeightProperty);
        }
    }

    // Stores the registry subscription on the box so it can be released when the registry changes or the box is
    // re-attached.
    private static readonly AttachedProperty<Subscription?> SubscriptionProperty =
        AvaloniaProperty.RegisterAttached<TextBox, Subscription?>("Subscription", typeof(ChipHighlight));

    /// <summary>
    /// Listens to the registry only while the control is in the visual tree. The registry lives as long as the
    /// page; a cell's controls come and go as the table scrolls, and a subscription kept past that held every
    /// discarded row alive (through the control's parents). Re-applies on re-attach — the registry may have
    /// changed while the control was out of the tree.
    /// </summary>
    private sealed class Subscription : IDisposable
    {
        private readonly Control _control;
        private readonly RentalChipRegistry _registry;
        private readonly Action _apply;
        private bool _listening;

        public Subscription(Control control, RentalChipRegistry registry, Action apply)
        {
            _control = control;
            _registry = registry;
            _apply = apply;
            control.AttachedToVisualTree += OnAttached;
            control.DetachedFromVisualTree += OnDetached;
            if (control.IsAttachedToVisualTree())
                Listen();
        }

        private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            Listen();
            _apply();
        }

        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => StopListening();

        private void OnRegistryChanged(object? sender, EventArgs e) => _apply();

        private void Listen()
        {
            if (_listening)
                return;
            _registry.Changed += OnRegistryChanged;
            _listening = true;
        }

        private void StopListening()
        {
            if (!_listening)
                return;
            _registry.Changed -= OnRegistryChanged;
            _listening = false;
        }

        public void Dispose()
        {
            StopListening();
            _control.AttachedToVisualTree -= OnAttached;
            _control.DetachedFromVisualTree -= OnDetached;
        }
    }
}
