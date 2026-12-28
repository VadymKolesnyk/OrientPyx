using OrientPyx.Presentation.Views.Pages;
using Avalonia.VisualTree;
using Avalonia.Controls;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>«Класичне жеребкування»: the «Спосіб» column is remembered per day, the «Посів і гандикап» card comes and
/// goes with the rows' methods, and a handicap row shows the first free minute from the earlier days' results.</summary>
[Collection(AppCollection.Name)]
public sealed class ClassicDrawUiTests
{
    private readonly HeadlessApp _app;

    public ClassicDrawUiTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Fact]
    public async Task MethodIsRemembered_CardComesAndGoes_HandicapShowsTheFirstFreeMinute()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_classic"), dayCount: 2);
        await c.AddControlsAsync(1, "31");
        await c.AddControlsAsync(2, "31");
        await c.AddGroupAsync("Ч21", "31");
        var start = new TimeSpan(10, 0, 0);
        foreach (var (name, chip, minutes) in new[] { ("A", "901", 30), ("B", "902", 35), ("C", "903", 40) })
        {
            await c.AddRunnerAsync(name, chip[^1..], chip, "Ч21");
            await c.AddReadoutAsync(1, chip, "31", start, start + TimeSpan.FromMinutes(minutes));
        }
        await c.SelectAsync(2);
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenClassicDrawCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<ClassicDrawViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => page.Groups.Count == 1, what: "the group row");
        var row = page.Groups[0];
        Assert.True(row.CanChooseMethod);
        Assert.Equal(DrawMethod.Draw, row.Method);
        Assert.False(page.ShowSeedingCard);

        // Handicap on: the card appears, the earlier day is offered.
        await _app.OnUiAsync(() => row.SelectedMethod = row.MethodOptions.Single(o => o.Value == DrawMethod.Pursuit));
        Assert.True(page.ShowSeedingCard);
        Assert.True(page.Seeding.ShowPursuit);
        Assert.False(page.Seeding.ShowSeeding);
        var day1 = Assert.Single(page.Seeding.Days);
        await _app.OnUiAsync(() =>
        {
            row.Start = "10:00:00";
            row.Interval = "00:01:00";
            day1.IsChecked = true;
        });

        // Leader 30:00, lags 0 / 5 / 10 min, all within the 30 min maximum: the last start 10:10, free from 10:11.
        await _app.WaitUntilAsync(() => row.FreeMinute == "10:11:00", what: "free minute of the handicap");

        // The choice and the checked day are the page's memory for the day.
        var editor = Core.GetRequiredService<ICompetitionEditorService>();
        await _app.WaitUntilAsync(() =>
        {
            var s = editor.GetDrawSettingsAsync(c.Day(2).Id, DrawSettingsKind.Classic).GetAwaiter().GetResult();
            return s is { } && s.Rows.Single().Method == DrawMethod.Pursuit && s.Seeding.DayIds.Contains(c.Day(1).Id);
        }, what: "settings saved");

        // Back to the draw: the card goes.
        await _app.OnUiAsync(() => row.SelectedMethod = row.MethodOptions.Single(o => o.Value == DrawMethod.Draw));
        Assert.False(page.ShowSeedingCard);
    }

    [Fact]
    public async Task OneMenuItem_OpensTheTabUsedLast_AndEveryTabOpensItsPage()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_draw_switch"));
        await c.SelectAsync();
        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.OnUiAsync(() => _app.Vm.OpenDrawCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        Assert.IsType<DrawViewModel>(Shell().SelectedPage);

        await ClickTabAsync(1);
        await _app.WaitUntilAsync(() => Shell().SelectedPage is ClassicDrawViewModel, what: "the classic tab");
        await _app.SettleAsync();
        Assert.Equal(1, await _app.OnUiAsync(() => Tabs().SelectedIndex));

        await ClickTabAsync(2);
        await _app.WaitUntilAsync(() => Shell().SelectedPage is MassStartDrawViewModel, what: "the mass start tab");
        await _app.SettleAsync();
        Assert.Equal(2, await _app.OnUiAsync(() => Tabs().SelectedIndex));

        await _app.OnUiAsync(() => _app.Vm.OpenGroupsCommand.ExecuteAsync(null));
        await _app.OnUiAsync(() => _app.Vm.OpenStartDrawCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        Assert.IsType<MassStartDrawViewModel>(Shell().SelectedPage);

        await ClickTabAsync(0);
        await _app.WaitUntilAsync(() => Shell().SelectedPage is DrawViewModel, what: "by start groups");
        await _app.SettleAsync();
        Assert.Equal(0, await _app.OnUiAsync(() => Tabs().SelectedIndex));
    }

    [Fact]
    public async Task EveryTabOpensTheStartAnalysis_AndTheDrawnTableTakesItsChanges()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_draw_analysis"));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч21", "31");
        foreach (var (name, number) in new[] { ("A", "1"), ("B", "2"), ("C", "3") })
            await c.AddRunnerAsync(name, number, "90" + number, "Ч21");
        await c.SelectAsync();
        await OpenCompetitionAsync(c.Summary.Identifier);
        var editor = Core.GetRequiredService<ICompetitionEditorService>();

        await _app.OnUiAsync(() => _app.Vm.OpenClassicDrawCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var classic = Assert.IsType<ClassicDrawViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => classic.Groups.Count == 1, what: "the group row");
        _ = _app.OnUiAsync(() => classic.RunDrawCommand.ExecuteAsync(null));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ConfirmDialogViewModel, what: "the draw's question");
        await _app.OnUiAsync(() => ((ConfirmDialogViewModel)_app.Vm.Dialogs.Current!).ConfirmCommand.Execute(null));
        await _app.WaitUntilAsync(() => classic.Results.Count == 3 && classic.StatusMessage.Length > 0, what: "the draw");
        await _app.SettleAsync();
        await _app.ScreenshotAsync("draw-start-analysis-button");

        // The first starter goes last: stored, and the table under the draw shows the same.
        var first = classic.Results[0].FullName;
        var analysis = await OpenAnalysisAsync();
        await _app.OnUiAsync(() =>
        {
            analysis.MoveTo(analysis.Members[0], 3);
            analysis.ConfirmCommand.Execute(null);
        });
        await _app.WaitUntilAsync(() => classic.Results.Count == 3 && classic.Results[2].FullName == first, what: "the changed order");
        var stored = (await editor.GetStartOrderDataAsync(c.Day(1).Id)).Groups.Single().Members;
        Assert.Equal(stored.Select(m => (m.FullName, m.StartTime)), classic.Results.Select(r => (r.FullName, (TimeSpan?)r.StartTime)));

        foreach (var tab in new[] { 0, 2 })
        {
            await ClickTabAsync(tab);
            await _app.WaitUntilAsync(() => tab == 0 ? Shell().SelectedPage is DrawViewModel : Shell().SelectedPage is MassStartDrawViewModel, what: "the tab");
            await _app.SettleAsync();
            var dialog = await OpenAnalysisAsync();
            Assert.Equal(first, dialog.Members[2].Member.FullName);
            await _app.OnUiAsync(() => dialog.CancelCommand.Execute(null));
            await _app.SettleAsync();
            Assert.Null(_app.Vm.Dialogs.Current);
        }

        // The smallest window: the button stays on the page.
        var (width, height) = await _app.OnUiAsync(() => (_app.Window.Width, _app.Window.Height));
        await _app.OnUiAsync(() => { _app.Window.Width = _app.Window.MinWidth; _app.Window.Height = _app.Window.MinHeight; });
        await _app.SettleAsync();
        await _app.ScreenshotAsync("draw-start-analysis-button-small");
        await _app.OnUiAsync(() => { _app.Window.Width = width; _app.Window.Height = height; });
    }

    // Presses «Аналіз старту» of the draw page on screen.
    private async Task<StartOrderViewModel> OpenAnalysisAsync()
    {
        await _app.OnUiAsync(() =>
        {
            var label = _app.Window.GetVisualDescendants().OfType<OrientPyx.Presentation.Controls.ShortLabel>()
                .Single(l => l.IsEffectivelyVisible && l.Full == _app.Vm.Localization.Get("Participants.StartOrder"));
            label.FindAncestorOfType<Button>()!.Command!.Execute(null);
        });
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is StartOrderViewModel, what: "the start analysis");
        await _app.SettleAsync();
        return (StartOrderViewModel)_app.Vm.Dialogs.Current!;
    }

    // The tab strip of the draw page on screen.
    private TabControl Tabs() => _app.Window.GetVisualDescendants().OfType<DrawMethodSwitchView>()
        .Single(v => v.IsEffectivelyVisible).GetVisualDescendants().OfType<TabControl>().Single();

    private Task ClickTabAsync(int index) => _app.OnUiAsync(() => { Tabs().SelectedIndex = index; });

    [Fact]
    public async Task LanesDraw_RatingColumnComesWithSeeding_AndGoesWithout()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_lanes_rating"), dayCount: 2);
        await c.AddControlsAsync(1, "31");
        await c.AddControlsAsync(2, "31");
        await c.AddGroupAsync("Ч21", "31");
        var start = new TimeSpan(10, 0, 0);
        foreach (var (name, chip, minutes) in new[] { ("A", "901", 30), ("B", "902", 35), ("C", "903", 40) })
        {
            await c.AddRunnerAsync(name, chip[^1..], chip, "Ч21");
            await c.AddReadoutAsync(1, chip, "31", start, start + TimeSpan.FromMinutes(minutes));
        }
        await c.SelectAsync(2);
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenDrawCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<DrawViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => page.StartGroups.Count > 0, what: "the lanes");

        async Task RunAsync()
        {
            _ = _app.OnUiAsync(() => page.RunDrawCommand.ExecuteAsync(null));
            await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ConfirmDialogViewModel, what: "run confirmation");
            var dialog = (ConfirmDialogViewModel)_app.Vm.Dialogs.Current!;
            await _app.OnUiAsync(() => dialog.ConfirmCommand.Execute(null));
            // The previous run's rows may still be there: wait for the run's own status line.
            await _app.WaitUntilAsync(() => page.HasResults && page.StatusMessage.Length > 0, what: "the draw result");
        }

        // Without «Посів»: no column, no labels.
        await RunAsync();
        Assert.False(page.ShowRatingColumn);
        Assert.All(page.Results, r => Assert.False(r.ShowRating));

        // With «Посів» (the earlier day's place): the column and a label for every rated runner.
        await _app.OnUiAsync(() => page.SeedingEnabled = true);
        await _app.OnUiAsync(() => page.Seeding.Days.Single().IsChecked = true);
        await RunAsync();
        Assert.True(page.ShowRatingColumn);
        Assert.All(page.Results, r => Assert.True(r.ShowRating));
        Assert.Contains(page.Results, r => r.RatingLabel.Length > 0);

        // Off again: the column goes with the next run.
        await _app.OnUiAsync(() => page.SeedingEnabled = false);
        await RunAsync();
        Assert.False(page.ShowRatingColumn);
    }

    private async Task OpenCompetitionAsync(string identifier)
    {
        await _app.SettleAsync();
        if (_app.Vm.IsEventSelected)
        {
            await _app.OnUiAsync(() => _app.Vm.ChangeEventCommand.ExecuteAsync(null));
            await _app.SettleAsync();
        }
        else if (_app.Vm.CurrentView is CreateEventViewModel create)
        {
            await _app.OnUiAsync(() => create.CancelCommand.Execute(null));
            await _app.SettleAsync();
        }
        await _app.WaitUntilAsync(() => _app.Vm.CurrentView is EventSelectionViewModel, what: "picker shown");
        var selection = (EventSelectionViewModel)_app.Vm.CurrentView;
        if (!selection.Events.Any(e => e.Identifier == identifier))
        {
            var items = await selection.FetchEventsAsync();
            await _app.OnUiAsync(() => selection.Populate(items));
        }
        await _app.WaitUntilAsync(() => selection.Events.Any(e => e.Identifier == identifier), what: $"{identifier} listed");
        await _app.OnUiAsync(async () =>
        {
            selection.SelectedEvent = selection.Events.Single(e => e.Identifier == identifier);
            await selection.OpenCommand.ExecuteAsync(null);
        });
        await _app.WaitUntilAsync(() => _app.Vm.IsEventSelected, what: $"{identifier} opened");
        await _app.SettleAsync();
    }

    private ShellViewModel Shell()
    {
        var field = typeof(MainWindowViewModel).GetField("_shell", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (ShellViewModel)field.GetValue(_app.Vm)!;
    }
}
