using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// A rogaine team is a team of the day (the same entity a relay team is) with no legs: the participant tables' «Команда»
/// cell, «Команди» (its runners, no legs), the menu, and an import's «Команда» column — only in a rogaine group. The
/// scoring is the same as before (only the controls every member took count).
/// </summary>
[Collection(AppCollection.Name)]
public sealed class RogaineTeamsTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();

    private static TimeSpan T(int h, int m) => new(h, m, 0);

    // A rogaine day: group Open (31 = 3 points, 42 = 4) and an individual group Ч21; runners A, B, C in Open, D in Ч21.
    private static async Task<CompetitionBuilder> BuildAsync()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("rogteams"), discipline: DisciplineId.Rogaine);
        var cps = await c.AddControlsAsync(1, "31", "42");
        foreach (var cp in cps)
        {
            cp.Points = int.Parse(cp.Code[..1]);
            await Store.UpdateControlPointAsync(c.Folder, cp);
        }
        await c.AddGroupAsync("Open", "31 42", s => s.TimeLimitSeconds = 60 * 60);
        await c.AddGroupAsync("Ч21", "31 42", s => s.DisciplineOverride = DisciplineId.SetCourse);
        await c.AddRunnerAsync("A", "1", "1001", "Open", T(10, 0));
        await c.AddRunnerAsync("B", "2", "1002", "Open", T(10, 0));
        await c.AddRunnerAsync("C", "3", "1003", "Open", T(10, 0));
        await c.AddRunnerAsync("D", "4", "1004", "Ч21", T(10, 0));
        await c.SelectAsync();
        return c;
    }

    private static Task<TeamPlacementOutcome> EditTeamAsync(CompetitionBuilder c, string runner, string name) =>
        Editor.EditRunnerTeamAsync(new TeamCellEdit(c.Runners[runner].Id, c.Day(1).Id, TeamField.Name, name, TeamChoice.Ask));

    private static async Task<TeamPlacement?> TeamOfAsync(CompetitionBuilder c, string runner) =>
        (await Editor.GetParticipantDayRowsAsync()).Single(r => r.ParticipantId == c.Runners[runner].Id).Relay;

    [Fact]
    public async Task TheTeamCellPutsARunnerOnTheRogaineTeamOfTheDay()
    {
        var c = await BuildAsync();

        // A new name makes the team (no number, no legs); the same name in another case joins it.
        var created = await EditTeamAsync(c, "A", "Альфа");
        Assert.Equal(TeamPlacementStatus.Placed, created.Status);
        Assert.True(created.TeamCreated);
        Assert.Equal(TeamPlacementStatus.Placed, (await EditTeamAsync(c, "B", " альфа ")).Status);
        var a = (await TeamOfAsync(c, "A"))!;
        var b = (await TeamOfAsync(c, "B"))!;
        Assert.Equal(a.TeamId, b.TeamId);
        Assert.Equal("Альфа", a.TeamName);
        Assert.Null(a.TeamNumber);
        Assert.Null(a.Leg);
        Assert.False(a.HasLegs);
        Assert.False(a.IsIncomplete);

        // The scoring is the rogaine's: only the control both took counts, for both, and they share the place.
        await c.AddReadoutAsync(1, "1001", "31 42", T(10, 0), T(10, 40));
        await c.AddReadoutAsync(1, "1002", "31", T(10, 0), T(10, 41));
        var r = await c.ResultsAsync();
        Assert.Equal(3, r["A"].Score);
        Assert.Equal(3, r["B"].Score);
        Assert.Equal(r["A"].Place, r["B"].Place);

        // A runner of an individual group typing a team's name joins it in the team's group (as on a relay day).
        var moved = await EditTeamAsync(c, "D", "Альфа");
        Assert.Equal(TeamPlacementStatus.Placed, moved.Status);
        Assert.Equal("Open", moved.MovedToGroup);
        Assert.Equal(a.TeamId, (await TeamOfAsync(c, "D"))!.TeamId);

        // An empty cell takes the runner off the team.
        Assert.Equal(TeamPlacementStatus.Released, (await EditTeamAsync(c, "B", "")).Status);
        Assert.Null(await TeamOfAsync(c, "B"));
    }

    [Fact]
    public async Task TheTeamsPageListsARogaineTeamWithItsRunnersAndNoLegs()
    {
        var c = await BuildAsync();
        await EditTeamAsync(c, "A", "Альфа");
        await EditTeamAsync(c, "B", "Альфа");

        var menu = await Editor.GetRelayMenuInfoAsync();
        Assert.True(menu.HasRogaineGroups);
        Assert.False(menu.HasRelayGroups);
        Assert.True(menu.HasTeamGroups);

        var data = await Editor.GetTeamsDataAsync();
        var group = Assert.Single(data.Groups);                     // Open only: Ч21 runs no teams
        Assert.Equal("Open", group.GroupName);
        Assert.False(group.HasLegs);
        var team = Assert.Single(data.Teams);
        Assert.False(team.HasLegs);
        Assert.Empty(team.Legs);
        Assert.Empty(team.Unplaced);
        Assert.Equal(["A", "B"], team.Members.Select(m => m.FullName));

        // «Додати до команди»: C joins without a leg; a leg is refused.
        var refused = await Editor.PlaceTeamRunnerAsync(
            new TeamPlacementRequest(c.Runners["C"].Id, c.Day(1).Id, null, 1, TeamId: team.Id));
        Assert.Equal(TeamPlacementStatus.LegOutOfRange, refused.Status);
        var joined = await Editor.PlaceTeamRunnerAsync(
            new TeamPlacementRequest(c.Runners["C"].Id, c.Day(1).Id, null, null, TeamId: team.Id));
        Assert.Equal(TeamPlacementStatus.Placed, joined.Status);
        Assert.Equal(["A", "B", "C"], Assert.Single((await Editor.GetTeamsDataAsync()).Teams).Members.Select(m => m.FullName));
    }

    [Fact]
    public async Task CopyingADayTakesTheRunnersRogaineTeamsAlong()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("rogcopy"), dayCount: 2, discipline: DisciplineId.Rogaine);
        await c.AddControlsAsync(1, "31");
        await c.AddControlsAsync(2, "31");
        await c.AddGroupAsync("Open", "31");
        await c.AddRunnerAsync("A", "1", "1001", "Open", days: [1], team: "Альфа");
        await c.AddRunnerAsync("B", "2", "1002", "Open", days: [1], team: "Альфа");
        await c.AddRunnerAsync("C", "3", "1003", "Open", days: [1]);
        await c.SelectAsync();

        var result = await Editor.CopyParticipantsBetweenDaysAsync(
            new CopyParticipantsRequest(c.Day(1).Id, c.Day(2).Id, new CopyParticipantsOptions()));
        Assert.Equal(3, result.Copied);

        var team = Assert.Single(await Store.GetTeamsAsync(c.Folder, c.Day(2).Id));
        Assert.Equal("Альфа", team.Name);
        Assert.NotEqual((await Store.GetTeamsAsync(c.Folder, c.Day(1).Id)).Single().Id, team.Id);   // the day's own team
        var links = (await Store.GetParticipantDaysAsync(c.Folder, c.Day(2).Id)).ToDictionary(l => l.ParticipantId);
        Assert.Equal(team.Id, links[c.Runners["A"].Id].TeamId);
        Assert.Equal(team.Id, links[c.Runners["B"].Id].TeamId);
        Assert.Null(links[c.Runners["C"].Id].TeamId);
    }

    [Fact]
    public async Task AnImportPutsTheTeamColumnOnTheRogaineTeamOfTheDayOnly()
    {
        var c = await BuildAsync();
        var file = new UofParticipantData
        {
            Participants =
            [
                new UofParticipant { FullName = "Сокіл Перший", Group = "Open", DayNumbers = [1], Team = "Сокіл" },
                new UofParticipant { FullName = "Сокіл Другий", Group = "Open", DayNumbers = [1], Team = " сокіл " },
                new UofParticipant { FullName = "Сокіл Третій", Group = "Ч21", DayNumbers = [1], Team = "Сокіл" },
            ],
        };
        await Editor.ImportParticipantsAsync(file, clearFirst: false, ParticipantImportScope.AllDays);

        var teams = await Store.GetTeamsAsync(c.Folder, c.Day(1).Id);
        var team = Assert.Single(teams);                            // one team, in the rogaine group
        Assert.Equal(c.Groups["Open"].Id, team.GroupId);
        Assert.Equal("Сокіл", team.Name);
        Assert.Null(team.Number);
        var participants = (await Store.GetParticipantsAsync(c.Folder)).ToDictionary(p => p.FullName, p => p.Id);
        var links = (await Store.GetParticipantDaysAsync(c.Folder, c.Day(1).Id)).ToDictionary(l => l.ParticipantId);
        Assert.Equal(team.Id, links[participants["Сокіл Перший"]].TeamId);
        Assert.Equal(team.Id, links[participants["Сокіл Другий"]].TeamId);
        Assert.Null(links[participants["Сокіл Перший"]].Leg);
        Assert.Null(links[participants["Сокіл Третій"]].TeamId);    // an individual group: no team
    }
}
