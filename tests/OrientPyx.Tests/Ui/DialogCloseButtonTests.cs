using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.Views.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// Every modal has the «×» in its header (<see cref="DialogCloseButton"/>) bound to the command Escape runs there, and
/// a real click on it closes the dialog.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class DialogCloseButtonTests
{
    private readonly HeadlessApp _app;

    public DialogCloseButtonTests(HeadlessApp app) => _app = app;

    [Fact]
    public void EveryDialogViewHasTheCross()
    {
        var dir = Path.Combine(TestEnvironment.RepoRoot, "src", "OrientPyx.Presentation", "Views", "Dialogs");
        var missing = Directory.EnumerateFiles(dir, "*.axaml")
            .Where(f => !Regex.IsMatch(File.ReadAllText(f), @"<controls:DialogCloseButton\b[^>]*Command=""\{Binding \w+Command\}"""))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0, "Dialogs without the «×»: " + string.Join(", ", missing));
    }

    [Fact]
    public async Task ClickOnTheCrossClosesTheDialog()
    {
        await _app.OnUiAsync(() => _app.Vm.Settings.ShowHelpCommand.Execute(null));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ScreenHelpViewModel, what: "help dialog");
        await _app.SettleAsync();
        await _app.ScreenshotAsync("dialog-close-cross");

        var point = await _app.OnUiAsync(() =>
        {
            var cross = _app.Window.GetVisualDescendants().OfType<DialogCloseButton>()
                .Single(b => b.FindAncestorOfType<ScreenHelpView>() is not null);
            Assert.False(cross.Focusable);
            return cross.TranslatePoint(new Point(cross.Bounds.Width / 2, cross.Bounds.Height / 2), _app.Window)
                   ?? throw new InvalidOperationException("the cross is not in the window");
        });
        await _app.OnUiAsync(() => _app.Window.MouseDown(point, MouseButton.Left));
        await _app.OnUiAsync(() => _app.Window.MouseUp(point, MouseButton.Left));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is null, what: "help dialog closed");
    }
}
