using System.Text.RegularExpressions;

namespace OrientPyx.Localization;

/// <summary>
/// Rewrites the keyboard shortcuts in a UI text the way macOS writes them: «Ctrl+Shift+E» → «⇧⌘E», «Ctrl+P» → «⌘P»,
/// a lone «Ctrl» («Утримуйте Ctrl…») → «Cmd». The app takes Cmd for every Ctrl shortcut on macOS
/// (<c>PlatformKeys</c> in Presentation), so the texts keep one Windows spelling in the JSON and are rewritten once at
/// load. «Ctrl і колесо миші» / «Ctrl and the mouse wheel» (zoom in a browser) is left alone — that one is the browser's.
/// «Ctrl+H» (hide a column) becomes «⌃H», since Cmd+H hides the app on macOS, and the Delete key of the tables becomes
/// «⌘⌫» (a Mac keyboard's «delete» is Backspace).
/// </summary>
public static partial class ShortcutText
{
    public static string ToMac(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        if (text.Contains("Delete", StringComparison.Ordinal))
        {
            text = text.Replace("клавіша Delete", "клавіші ⌘⌫", StringComparison.Ordinal)
                       .Replace("the Delete key", "⌘⌫", StringComparison.Ordinal);
            text = DeleteKeyBeforeDash().Replace(text, "⌘⌫");
        }
        if (!text.Contains("Ctrl", StringComparison.Ordinal))
            return text;
        text = CtrlH().Replace(text, "⌃H");
        text = CtrlAltShift().Replace(text, "⌥⇧⌘");
        text = CtrlShift().Replace(text, "⇧⌘");
        text = CtrlAlt().Replace(text, "⌥⌘");
        text = CtrlPlus().Replace(text, "⌘");
        return LoneCtrl().Replace(text, "Cmd");
    }

    [GeneratedRegex(@"(?<=: )Delete(?= — )")]
    private static partial Regex DeleteKeyBeforeDash();

    [GeneratedRegex(@"\bCtrl\+H\b")]
    private static partial Regex CtrlH();

    [GeneratedRegex(@"\bCtrl\+Alt\+Shift\+")]
    private static partial Regex CtrlAltShift();

    [GeneratedRegex(@"\bCtrl\+Shift\+")]
    private static partial Regex CtrlShift();

    [GeneratedRegex(@"\bCtrl\+Alt\+")]
    private static partial Regex CtrlAlt();

    [GeneratedRegex(@"\bCtrl\+")]
    private static partial Regex CtrlPlus();

    [GeneratedRegex(@"\bCtrl\b(?!\s+(?:і|and)\s+(?:колес|the\s+mouse))")]
    private static partial Regex LoneCtrl();
}
