using Avalonia.Input;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// The «command» modifier of keyboard shortcuts per OS: Ctrl on Windows / Linux; on macOS Cmd (⌘) — and Ctrl too, so a
/// judge used to Windows is not stopped. A click with a modifier (Ctrl+click = delete without asking) takes only Cmd on
/// macOS, where Ctrl+click is the context-menu click. Every shortcut check in the app goes through here instead of
/// testing <see cref="KeyModifiers.Control"/>; the hints shown next to menu items go through <see cref="Format"/>.
/// </summary>
public static class PlatformKeys
{
    /// <summary>True on macOS. Settable so tests can check both behaviours on any OS.</summary>
    public static bool IsMac { get; set; } = OperatingSystem.IsMacOS();

    // The optional «mac» argument lets a test ask for either OS without touching the shared IsMac.

    /// <summary>The command modifier is held (others may be too — test Shift / Alt separately).</summary>
    public static bool HasCommand(KeyModifiers modifiers, bool? mac = null) =>
        (modifiers & ((mac ?? IsMac) ? KeyModifiers.Control | KeyModifiers.Meta : KeyModifiers.Control)) != 0;

    /// <summary>Exactly the command modifier and nothing else (Ctrl+P, not Ctrl+Shift+P).</summary>
    public static bool IsCommandOnly(KeyModifiers modifiers, bool? mac = null) =>
        modifiers == KeyModifiers.Control || ((mac ?? IsMac) && modifiers == KeyModifiers.Meta);

    /// <summary>A click with the command modifier: Ctrl, or on macOS Cmd only.</summary>
    public static bool IsCommandClick(KeyModifiers modifiers, bool? mac = null) =>
        (modifiers & ((mac ?? IsMac) ? KeyModifiers.Meta : KeyModifiers.Control)) != 0;

    /// <summary>
    /// The «delete the row» key of a table: Delete everywhere, and on macOS also Cmd+Backspace — a Mac keyboard's
    /// «delete» key is Backspace (Delete there is fn+delete).
    /// </summary>
    public static bool IsDeleteRowKey(Key key, KeyModifiers modifiers, bool? mac = null) =>
        key == Key.Delete || ((mac ?? IsMac) && key == Key.Back && (modifiers & KeyModifiers.Meta) != 0);

    /// <summary>
    /// The row delete skips its confirmation: Ctrl (Cmd on macOS) with Delete; Option with Cmd+Backspace, whose Cmd is
    /// already the shortcut itself.
    /// </summary>
    public static bool DeleteSkipsConfirmation(Key key, KeyModifiers modifiers, bool? mac = null) =>
        key == Key.Back ? (modifiers & KeyModifiers.Alt) != 0 : HasCommand(modifiers, mac);

    /// <summary>
    /// The context-menu click of macOS: Ctrl with the (left) button, no Cmd. Avalonia reports it as a plain left press
    /// with the Control modifier, so a handler that waits for the right button never sees it.
    /// </summary>
    public static bool IsMacContextClick(bool leftButton, KeyModifiers modifiers, bool? mac = null) =>
        (mac ?? IsMac) && leftButton && (modifiers & KeyModifiers.Control) != 0 && (modifiers & KeyModifiers.Meta) == 0;

    /// <summary>A press that asks for a context menu: the right button, or Ctrl+click on macOS.</summary>
    public static bool IsContextPress(PointerPointProperties properties, KeyModifiers modifiers, bool? mac = null) =>
        properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed
        || IsMacContextClick(properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed, modifiers, mac);

    /// <summary>A release that ends a context-menu click (see <see cref="IsContextPress"/>).</summary>
    public static bool IsContextRelease(MouseButton initialButton, KeyModifiers modifiers, bool? mac = null) =>
        initialButton == MouseButton.Right || IsMacContextClick(initialButton == MouseButton.Left, modifiers, mac);

    /// <summary>
    /// The key that switches a table's fill-handle drag between a copy and a series: Ctrl, on macOS Option (⌥) — Ctrl+click
    /// is the context click there (Google Sheets does the same).
    /// </summary>
    public static bool IsFillToggle(KeyModifiers modifiers, bool? mac = null) =>
        (modifiers & ((mac ?? IsMac) ? KeyModifiers.Alt : KeyModifiers.Control)) != 0;

    /// <summary>The fill toggle key itself (see <see cref="IsFillToggle"/>), pressed or let go.</summary>
    public static bool IsFillToggleKey(Key key, bool? mac = null) =>
        (mac ?? IsMac) ? key is Key.LeftAlt or Key.RightAlt : key is Key.LeftCtrl or Key.RightCtrl;

    /// <summary>The fill toggle key as hints name it: «Ctrl», on macOS «⌥».</summary>
    public static string FillToggleName(bool? mac = null) => (mac ?? IsMac) ? "⌥" : "Ctrl";

    /// <summary>
    /// A shortcut hint as this OS writes it: «Ctrl+Shift+E» stays as it is off macOS and reads «⇧⌘E» on macOS (the
    /// modifiers in Apple's order ⌃⌥⇧⌘, then the key). «Ctrl+H» reads «⌃H» on macOS: Cmd+H is the system's «Hide
    /// OrientPyx» (the application menu takes it first), so hiding a column there is Ctrl+H.
    /// </summary>
    public static string Format(string gesture, bool? mac = null)
    {
        if (!(mac ?? IsMac) || string.IsNullOrEmpty(gesture) || !gesture.Contains('+'))
            return gesture;

        var parts = gesture.Split('+');
        var key = parts[^1];
        var modifiers = parts[..^1];
        if (key.Length == 0)
            return gesture;

        var alt = modifiers.Contains("Alt", StringComparer.OrdinalIgnoreCase) ? "⌥" : string.Empty;
        var shift = modifiers.Contains("Shift", StringComparer.OrdinalIgnoreCase) ? "⇧" : string.Empty;
        var ctrl = modifiers.Contains("Ctrl", StringComparer.OrdinalIgnoreCase);
        if (ctrl && modifiers.Length == 1 && key.Equals("H", StringComparison.OrdinalIgnoreCase))
            return "⌃H";
        var command = ctrl ? "⌘" : string.Empty;
        return alt + shift + command + key;
    }
}

/// <summary>
/// <c>{services:Gesture Ctrl+I}</c> in XAML: the shortcut hint of a menu row, written the way this OS writes it
/// (<see cref="PlatformKeys.Format"/>).
/// </summary>
public sealed class GestureExtension(string gesture) : Avalonia.Markup.Xaml.MarkupExtension
{
    public string Gesture { get; } = gesture;

    public override object ProvideValue(IServiceProvider serviceProvider) => PlatformKeys.Format(Gesture);
}
