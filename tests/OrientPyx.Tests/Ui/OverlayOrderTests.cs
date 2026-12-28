using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>The settings opened over a dialog lie on top of it, what they open lies on top of them, and the dialog underneath is
/// still there afterwards.</summary>
[Collection(AppCollection.Name)]
public sealed class OverlayOrderTests
{
    private readonly HeadlessApp _app;

    public OverlayOrderTests(HeadlessApp app) => _app = app;

    private static ILocalizationService Loc => TestEnvironment.Instance.Services.GetRequiredService<ILocalizationService>();

    [Fact]
    public async Task SettingsCoverTheOpenDialog_AndTheirOwnDialogsCoverThem()
    {
        await _app.SettleAsync();
        var vm = _app.Vm;
        var dialog = new ClockOffsetsViewModel(Loc, new ClockOffsets(TimeSpan.Zero, TimeSpan.Zero, new Dictionary<string, TimeSpan>()), []);
        try
        {
            Task shown = Task.CompletedTask;
            await _app.OnUiAsync(() => { shown = vm.Dialogs.ShowClockOffsetsAsync(dialog); });
            await _app.SettleAsync();
            Assert.Equal("DialogsBackdrop", await TopAsync());
            await _app.OnUiAsync(() => _app.Window.GetVisualDescendants().OfType<TextBox>()
                .First(b => b.IsEffectivelyVisible && b.GetVisualAncestors().OfType<Border>().Any(x => x.Name == "DialogsBackdrop")).Focus());
            Assert.True(await _app.OnUiAsync(FocusIsInDialog));

            await _app.OnUiAsync(() => vm.OpenSettingsCommand.Execute(null));
            await _app.SettleAsync();
            await _app.ScreenshotAsync("settings-over-dialog");
            Assert.Equal("SettingsBackdrop", await TopAsync());
            Assert.True(vm.IsDialogCovered);

            // Escape goes nowhere near the dialog underneath.
            await _app.OnUiAsync(() => Assert.False(FocusIsInDialog()));
            await PressAsync(Key.Escape);
            Assert.Same(dialog, vm.Dialogs.Current);

            // The settings' «?» opens over them; closing it leaves the settings over the dialog as before.
            await _app.OnUiAsync(() => vm.Settings.ShowHelpCommand.Execute(null));
            await _app.SettleAsync();
            Assert.Equal("DialogsBackdrop", await TopAsync());
            await _app.OnUiAsync(() => Assert.IsType<ScreenHelpViewModel>(vm.Dialogs.Current).CloseCommand.Execute(null));
            await _app.SettleAsync();
            Assert.Same(dialog, vm.Dialogs.Current);
            Assert.Equal("SettingsBackdrop", await TopAsync());

            // A question: it does not put the dialog before it back by itself.
            var question = new ConfirmDialogViewModel(Loc, "Participants.StartOrder.Title", "Participants.StartOrder.NoGroups", confirmKey: "Common.Ok");
            var answer = Task.FromResult(false);
            await _app.OnUiAsync(() => { answer = vm.Dialogs.ConfirmAsync(question); });
            await _app.SettleAsync();
            Assert.Equal("DialogsBackdrop", await TopAsync());
            await _app.OnUiAsync(() => question.ConfirmCommand.Execute(null));
            await _app.SettleAsync();
            Assert.True(await answer);
            Assert.Same(dialog, vm.Dialogs.Current);
            Assert.Equal("SettingsBackdrop", await TopAsync());

            // Settings closed: the dialog is on top, has the keyboard again and closes for good.
            await _app.OnUiAsync(() => vm.CloseSettingsCommand.Execute(null));
            await _app.SettleAsync();
            Assert.Equal("DialogsBackdrop", await TopAsync());
            Assert.True(await _app.OnUiAsync(FocusIsInDialog));
            await PressAsync(Key.Escape);
            Assert.Null(vm.Dialogs.Current);
            Assert.True(shown.IsCompleted);
        }
        finally
        {
            await _app.OnUiAsync(() =>
            {
                vm.CloseSettingsCommand.Execute(null);
                dialog.CancelCommand.Execute(null);
            });
            await _app.SettleAsync();
        }
    }

    [Fact]
    public async Task EnterAndEscapeDoNotAnswerAQuestionUnderTheSettings()
    {
        await _app.SettleAsync();
        var vm = _app.Vm;
        var question = new ConfirmDialogViewModel(Loc, "Participants.StartOrder.Title", "Participants.StartOrder.NoGroups", confirmKey: "Common.Ok");
        try
        {
            var answer = Task.FromResult(false);
            await _app.OnUiAsync(() => { answer = vm.Dialogs.ConfirmAsync(question); });
            await _app.SettleAsync();
            await _app.OnUiAsync(() => vm.OpenSettingsCommand.Execute(null));
            await _app.SettleAsync();
            await PressAsync(Key.Enter);
            await PressAsync(Key.Escape);
            Assert.False(answer.IsCompleted);

            await _app.OnUiAsync(() => vm.CloseSettingsCommand.Execute(null));
            await _app.SettleAsync();
            await PressAsync(Key.Escape);
            Assert.True(answer.IsCompleted);
            Assert.Null(vm.Dialogs.Current);
        }
        finally
        {
            await _app.OnUiAsync(() =>
            {
                vm.CloseSettingsCommand.Execute(null);
                question.CancelCommand.Execute(null);
            });
            await _app.SettleAsync();
        }
    }

    [Fact]
    public async Task SettingsCoverTheOtherOverlays()
    {
        await _app.SettleAsync();
        var vm = _app.Vm;
        try
        {
            await _app.OnUiAsync(() => vm.OpenAboutCommand.Execute(null));
            await _app.SettleAsync();
            Assert.Equal("AboutBackdrop", await TopAsync());
            await _app.OnUiAsync(() => vm.OpenSettingsCommand.Execute(null));
            await _app.SettleAsync();
            Assert.Equal("SettingsBackdrop", await TopAsync());
        }
        finally
        {
            await _app.OnUiAsync(() =>
            {
                vm.CloseSettingsCommand.Execute(null);
                vm.CloseAboutCommand.Execute(null);
            });
            await _app.SettleAsync();
        }
    }

    private async Task PressAsync(Key key)
    {
        await _app.OnUiAsync(() => _app.Window.KeyPress(key, RawInputModifiers.None, key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Escape, null));
        await _app.SettleAsync();
    }

    private bool FocusIsInDialog() => (_app.Window.FocusManager?.GetFocusedElement() as Visual)
        ?.GetSelfAndVisualAncestors().OfType<Border>().Any(b => b.Name == "DialogsBackdrop") == true;

    // The overlay a click in the middle of the window reaches.
    private Task<string?> TopAsync() => _app.OnUiAsync(() =>
    {
        var window = _app.Window;
        var hit = window.InputHitTest(new Point(window.Bounds.Width / 2, window.Bounds.Height / 2)) as Visual;
        return hit?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Name?.EndsWith("Backdrop") == true)?.Name;
    });
}
