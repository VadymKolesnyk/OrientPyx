using Avalonia.Input;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Tests.Core;

/// <summary>Cmd on macOS: the modifier checks, the menu hints and the shortcut spelling in the UI texts.</summary>
public sealed class PlatformShortcutTests
{
    [Fact]
    public void Command_IsCtrlOffMac_CtrlOrCmdOnMac()
    {
        Assert.True(PlatformKeys.HasCommand(KeyModifiers.Control, mac: false));
        Assert.False(PlatformKeys.HasCommand(KeyModifiers.Meta, mac: false));
        Assert.True(PlatformKeys.HasCommand(KeyModifiers.Meta, mac: true));
        Assert.True(PlatformKeys.HasCommand(KeyModifiers.Control | KeyModifiers.Shift, mac: true));

        Assert.True(PlatformKeys.IsCommandOnly(KeyModifiers.Meta, mac: true));
        Assert.False(PlatformKeys.IsCommandOnly(KeyModifiers.Meta | KeyModifiers.Shift, mac: true));
        Assert.False(PlatformKeys.IsCommandOnly(KeyModifiers.Meta, mac: false));
    }

    [Fact]
    public void CommandClick_IsCmdOnlyOnMac()
    {
        Assert.True(PlatformKeys.IsCommandClick(KeyModifiers.Control, mac: false));
        Assert.True(PlatformKeys.IsCommandClick(KeyModifiers.Meta, mac: true));
        Assert.False(PlatformKeys.IsCommandClick(KeyModifiers.Control, mac: true)); // Ctrl+click = context menu on macOS
    }

    [Fact]
    public void DeleteRow_IsCmdBackspaceToo_OnMac()
    {
        Assert.True(PlatformKeys.IsDeleteRowKey(Key.Delete, KeyModifiers.None, mac: false));
        Assert.False(PlatformKeys.IsDeleteRowKey(Key.Back, KeyModifiers.Control, mac: false));
        Assert.True(PlatformKeys.IsDeleteRowKey(Key.Back, KeyModifiers.Meta, mac: true));
        Assert.False(PlatformKeys.IsDeleteRowKey(Key.Back, KeyModifiers.None, mac: true)); // Backspace alone clears the cell

        Assert.True(PlatformKeys.DeleteSkipsConfirmation(Key.Delete, KeyModifiers.Control, mac: false));
        Assert.False(PlatformKeys.DeleteSkipsConfirmation(Key.Back, KeyModifiers.Meta, mac: true));
        Assert.True(PlatformKeys.DeleteSkipsConfirmation(Key.Back, KeyModifiers.Meta | KeyModifiers.Alt, mac: true));
    }

    [Fact]
    public void ContextClick_IsCtrlClickOnMac()
    {
        Assert.True(PlatformKeys.IsMacContextClick(true, KeyModifiers.Control, mac: true));
        Assert.False(PlatformKeys.IsMacContextClick(true, KeyModifiers.Control | KeyModifiers.Meta, mac: true));
        Assert.False(PlatformKeys.IsMacContextClick(true, KeyModifiers.Control, mac: false));
        Assert.True(PlatformKeys.IsContextRelease(MouseButton.Right, KeyModifiers.None, mac: false));
        Assert.True(PlatformKeys.IsContextRelease(MouseButton.Left, KeyModifiers.Control, mac: true));
        Assert.False(PlatformKeys.IsContextRelease(MouseButton.Left, KeyModifiers.Control, mac: false));
    }

    [Theory]
    [InlineData("Ctrl+H", "⌃H")]
    [InlineData("Ctrl+P", "⌘P")]
    [InlineData("Ctrl+Shift+E", "⇧⌘E")]
    [InlineData("Ctrl+Alt+X", "⌥⌘X")]
    [InlineData("F6", "F6")]
    public void Format_UsesMacSymbols(string gesture, string mac)
    {
        Assert.Equal(mac, PlatformKeys.Format(gesture, mac: true));
        Assert.Equal(gesture, PlatformKeys.Format(gesture, mac: false));
    }

    [Theory]
    [InlineData("Друк спліт-роздруківки (Ctrl+P)", "Друк спліт-роздруківки (⌘P)")]
    [InlineData("Ctrl+Shift+I — імпорт з CSV", "⇧⌘I — імпорт з CSV")]
    [InlineData("Ctrl+C / Ctrl+V — копіювати", "⌘C / ⌘V — копіювати")]
    [InlineData("Утримуйте Ctrl під час видалення", "Утримуйте Cmd під час видалення")]
    [InlineData("Hold Ctrl while deleting", "Hold Cmd while deleting")]
    [InlineData("(на комп'ютері — Ctrl і колесо миші)", "(на комп'ютері — Ctrl і колесо миші)")]
    [InlineData("(Ctrl and the mouse wheel)", "(Ctrl and the mouse wheel)")]
    [InlineData("Ctrl+H — сховати колонку", "⌃H — сховати колонку")]
    [InlineData("кнопка в рядку або клавіша Delete; з Ctrl — без підтвердження", "кнопка в рядку або клавіші ⌘⌫; з Cmd — без підтвердження")]
    [InlineData("the row button or the Delete key; hold Ctrl", "the row button or ⌘⌫; hold Cmd")]
    [InlineData("Рядки таблиці: Delete — видалити рядок.", "Рядки таблиці: ⌘⌫ — видалити рядок.")]
    [InlineData("Delete — {0}", "Delete — {0}")]
    public void Texts_SpellShortcutsTheMacWay(string text, string mac) => Assert.Equal(mac, ShortcutText.ToMac(text));

    [Fact]
    public void NoTextKeepsACtrlShortcutOnMac()
    {
        foreach (var culture in new[] { "uk-UA", "en-US" })
        {
            var json = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                typeof(JsonLocalizationService).Assembly.GetManifestResourceStream($"OrientPyx.Localization.Resources.{culture}.json")!)!;
            Assert.All(json, kv => Assert.DoesNotContain("Ctrl+", ShortcutText.ToMac(kv.Value)));
        }
    }
}
