using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>«Змагання → Рогейн»: the menu beside «Естафета», «Команди» of one kind, and the «Заліки» page.</summary>
[Collection(AppCollection.Name)]
public sealed class TeamRankingsUiTests
{
    private readonly HeadlessApp _app;

    public TeamRankingsUiTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    private static ICompetitionEditorService Editor => Core.GetRequiredService<ICompetitionEditorService>();

    [Fact]
    public async Task RogaineAndRelay_HaveMenusOfTheirOwn_AndTeamsOfTheirOwn()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_rogmenu"), discipline: DisciplineId.Rogaine);
        await c.AddGroupAsync("Ч", "31");
        await c.AddGroupAsync("R", "31", s => { s.DisciplineOverride = DisciplineId.Relay; s.LegCount = 2; });
        await c.AddRunnerAsync("Перший", "1", "", "Ч", team: "Вовки");
        await c.AddRunnerAsync("Етап", "", "", "R");
        await c.AddRelayTeamAsync("R", 101, "Азимут", 1, ("Етап", 1));
        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.WaitUntilAsync(() => _app.Vm.HasRogaineGroups && _app.Vm.IsRelayMenuVisible, what: "both menus");
        Assert.Equal(_app.Vm.Localization.Get("Menu.Competition.Relay"), _app.Vm.RelayMenuHeader);

        await _app.OnUiAsync(() => _app.Vm.OpenRogaineTeamsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<RelayTeamsViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => page.Teams.Count == 1, what: "the rogaine team");
        Assert.Equal("Вовки", page.Teams[0].Name);
        Assert.Equal(["Ч"], page.GroupOptions.Select(g => g.Label));
        var rogaineKey = page.UndoKey;

        // A new team is numbered over both kinds.
        await _app.OnUiAsync(() => page.AddTeamCommand.ExecuteAsync(null));
        await _app.WaitUntilAsync(() => page.Teams.Any(t => t.NumberText == "102"), what: "team 102");

        await _app.OnUiAsync(() => _app.Vm.OpenRelayTeamsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => page.Teams.Count == 1 && page.Teams[0].Name == "Азимут", what: "the relay team");
        Assert.Equal(["R"], page.GroupOptions.Select(g => g.Label));
        Assert.NotEqual(rogaineKey, page.UndoKey);
        AssertNoUiErrors();
    }

    [Fact]
    public async Task RogaineOnly_ShowsNoRelayMenu()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_rogonly"), discipline: DisciplineId.Rogaine);
        await c.AddGroupAsync("Ч", "31");
        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.WaitUntilAsync(() => _app.Vm.HasRogaineGroups, what: "the rogaine menu");
        Assert.False(_app.Vm.IsRelayMenuVisible);
    }

    [Fact]
    public async Task TheRankingsPage_SavesEveryMark_AndUndoesIt()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_rankings"), dayCount: 2, discipline: DisciplineId.Rogaine);
        foreach (var g in new[] { "Ч45", "Ч55", "Ч65" })
        {
            await c.AddGroupAsync(g, "31");
            await c.AddRunnerAsync("Т" + g, "", "", g, team: "Команда " + g);
        }
        await c.SelectAsync(); // the test reads the store through its own session
        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.OnUiAsync(() => _app.Vm.OpenTeamRankingsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<TeamRankingsViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => page.Rows.Count == 3, what: "three rankings");
        Assert.All(page.Rows, r => Assert.False(r.CanDelete));

        // A mark: the count follows, Ctrl+Z takes it off.
        var first = page.Rows[0];
        await _app.OnUiAsync(() => first.Cells[1].IsOn = true);
        await _app.WaitUntilAsync(() => first.TeamCount == 2, what: "Ч55 counted in Ч45");
        Assert.Equal(["Ч45", "Ч55"], await MembersAsync("Ч45"));
        await _app.OnUiAsync(() => _app.Vm.EditMenu.Refresh());
        await _app.OnUiAsync(() => _app.Vm.EditMenu.UndoCommand.ExecuteAsync(null));
        await _app.WaitUntilAsync(() => first.TeamCount == 1 && !first.Cells[1].IsOn, what: "the mark undone");

        // The group's own mark stays.
        await _app.OnUiAsync(() => first.Cells[0].IsOn = false);
        Assert.True(first.Cells[0].IsOn);

        // «Запропонувати» with one link left out.
        var suggest = _app.OnUiAsync(() => page.SuggestCommand.ExecuteAsync(null));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is TeamRankingPreviewViewModel, what: "the suggestion");
        var dialog = (TeamRankingPreviewViewModel)_app.Vm.Dialogs.Current!;
        Assert.Equal(3, dialog.Items.Count);
        await _app.SettleAsync();
        await _app.ScreenshotAsync("team-rankings-suggest");
        await _app.OnUiAsync(() => { dialog.Items[^1].IsOn = false; dialog.ConfirmCommand.Execute(null); });
        await suggest;
        await _app.WaitUntilAsync(() => page.Rows[0].TeamCount == 3, what: "the suggestion applied");
        Assert.Equal(["Ч55"], await MembersAsync("Ч55"));

        // An additional ranking: named, marked, its places chosen for the points.
        await _app.OnUiAsync(() => page.AddRankingCommand.ExecuteAsync(null));
        await _app.WaitUntilAsync(() => page.Rows.Count == 4, what: "«Абсолют»");
        var absolute = page.Rows[3];
        Assert.Same(absolute, page.SelectedRow);
        await _app.OnUiAsync(() => { absolute.Cells[0].IsOn = true; absolute.Cells[2].IsOn = true; });
        await _app.WaitUntilAsync(() => absolute.TeamCount == 2, what: "two groups in «Абсолют»");
        await _app.WaitUntilAsync(() => page.PointsRows[0].Options.Count == 2, what: "«Абсолют» offered for the points");
        await _app.OnUiAsync(() => page.PointsRows[0].Selected = page.PointsRows[0].Options[1]);
        await WaitForAsync(async () => (await Editor.GetTeamRankingsAsync()).PointsRanking.Values.Contains(absolute.Key), "the points ranking saved");

        // A name the day has is refused.
        await _app.OnUiAsync(() => absolute.Name = "Ч55");
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ConfirmDialogViewModel, what: "the name is taken");
        await _app.OnUiAsync(() => ((ConfirmDialogViewModel)_app.Vm.Dialogs.Current!).ConfirmCommand.Execute(null));
        await _app.WaitUntilAsync(() => absolute.Name == absolute.StoredName, what: "the name put back");

        // Other conditions: a red cell with the reason.
        await c.UpdateGroupSettingsAsync("Ч65", 1, s => s.TimeLimitSeconds = 3600);
        await _app.OnUiAsync(() => page.LoadAsync());
        await _app.WaitUntilAsync(() => page.Rows[0].Cells[2].IsRejected, what: "Ч65 rejected");
        Assert.Contains(_app.Vm.Localization.Get("TeamRankings.Mismatch.TimeLimit"), page.Rows[0].Cells[2].Reason);
        await _app.SettleAsync();
        await _app.ScreenshotAsync("team-rankings");

        // Another day takes the rankings over.
        await _app.OnUiAsync(() => page.SelectedDay = page.DayOptions[1]);
        await _app.WaitUntilAsync(() => page.Rows.Count == 3, what: "day 2 has none");
        var copy = _app.OnUiAsync(() => page.CopyFromDayCommand.ExecuteAsync(null));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is TeamRankingPreviewViewModel { IsReading: false, Lines.Count: 4 }, what: "the copy");
        await _app.SettleAsync();
        await _app.ScreenshotAsync("team-rankings-copy");
        await _app.OnUiAsync(() => ((TeamRankingPreviewViewModel)_app.Vm.Dialogs.Current!).ConfirmCommand.Execute(null));
        await copy;
        await _app.WaitUntilAsync(() => page.Rows.Count == 4, what: "the rankings copied");
        AssertNoUiErrors();

        async Task<string[]> MembersAsync(string name)
        {
            var data = await Editor.GetTeamRankingsAsync();
            return data.Rankings.Single(r => r.Name == name).GroupIds.Select(id => data.Groups.Single(g => g.GroupId == id).Name).ToArray();
        }
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition, string what)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await condition())
                return;
            await Task.Delay(50);
        }
        Assert.Fail("Timed out: " + what);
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

    private void AssertNoUiErrors()
    {
        if (_app.UiErrors.Count == 0)
            return;
        var text = string.Join(Environment.NewLine, _app.UiErrors.Select(e => e.ToString()));
        _app.UiErrors.Clear();
        Assert.Fail("The UI thread reported an exception:" + Environment.NewLine + text);
    }
}
