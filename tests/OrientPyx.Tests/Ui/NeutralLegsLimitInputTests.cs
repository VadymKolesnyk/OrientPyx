using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.Views.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>The «не більше» field of «Віднятий час на перегонах» puts the colon in itself: digits typed read as «хв:сс».</summary>
[Collection(AppCollection.Name)]
public sealed class NeutralLegsLimitInputTests
{
    private readonly HeadlessApp _app;

    public NeutralLegsLimitInputTests(HeadlessApp app) => _app = app;

    [Fact]
    public async Task DigitsTyped_GetTheColon_AndNothingElseIsTaken()
    {
        var vm = await _app.OnUiAsync(() => new NeutralLegsViewModel(_app.Vm.Localization,
        [
            new NeutralLegsGroup(Guid.NewGuid(), "A", true, [new CourseLeg("31", "32", 1, 2, [])], [new NeutralLeg("31", "32")]),
        ]));
        await _app.OnUiAsync(() => { _ = _app.Vm.Dialogs.ShowNeutralLegsAsync(vm); });
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is NeutralLegsViewModel, what: "neutral legs open");
        await _app.SettleAsync();
        var leg = vm.Groups[0].Legs[0];

        async Task<string> TypeAsync(string keys)
        {
            await _app.OnUiAsync(() =>
            {
                var box = _app.Window.GetVisualDescendants().OfType<TextBox>()
                    .Single(b => b.IsEffectivelyVisible && b.FindAncestorOfType<NeutralLegsView>() is not null);
                box.Text = string.Empty;
                box.Focus();
            });
            foreach (var key in keys)
                await _app.OnUiAsync(() => _app.Window.KeyTextInput(key.ToString()));
            return leg.LimitText;
        }

        try
        {
            Assert.Equal("01:00", await TypeAsync("0100"));
            Assert.Equal(TimeSpan.FromMinutes(1), leg.Limit);
            Assert.Equal("1:00", await TypeAsync("1:00"));
            Assert.Equal("01:00", await TypeAsync("01:00"));      // the colon typed by hand as well
            Assert.Equal("00:45", await TypeAsync("0a0-45"));
            Assert.Equal("01:5", await TypeAsync("015x"));
            Assert.True(leg.IsLimitInvalid);      // not finished yet
        }
        finally
        {
            await _app.OnUiAsync(() => vm.CancelCommand.Execute(null));
            await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is null, what: "neutral legs closed");
        }
    }
}
