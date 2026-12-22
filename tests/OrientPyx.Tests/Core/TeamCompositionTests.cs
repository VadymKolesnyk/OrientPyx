using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>The composition of a rogaine team (Правила, розд. XII): on «Команди» and in the day readiness check.</summary>
[Collection(AppCollection.Name)]
public sealed class TeamCompositionTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static readonly IDisciplineStrategy Rogaine =
        Sp.GetRequiredService<IDisciplineStrategyProvider>().For(DisciplineId.Rogaine);

    private static readonly DateTimeOffset Day = At(2026, 6, 6);

    private static DateTimeOffset At(int y, int m, int d) => new(y, m, d, 0, 0, 0, TimeSpan.Zero);

    private static TeamCompositionMember P(Sex? sex, DateTimeOffset? born) => new("X", sex, born);

    private static TeamCompositionIssueKind[] Kinds(string group, int hours, params TeamCompositionMember[] members) =>
        TeamComposition.Check(Rogaine, group, hours * 3600, Day, members).Issues.Select(i => i.Kind).ToArray();

    private static readonly TeamCompositionMember Man = P(Sex.Male, At(1990, 5, 1));
    private static readonly TeamCompositionMember Woman = P(Sex.Female, At(1990, 5, 1));

    [Fact]
    public void SizeAndSexes()
    {
        Assert.Empty(Kinds("Ч", 24, Man, Man));
        Assert.Empty(Kinds("МІКС", 24, Man, Woman, Man));
        Assert.Equal([TeamCompositionIssueKind.Size], Kinds("Ч", 6, Man));
        Assert.Equal([TeamCompositionIssueKind.Size], Kinds("Ч", 6, Man, Man, Man, Man));
        Assert.Equal([TeamCompositionIssueKind.NoWoman], Kinds("МІКС", 6, Man, Man));
        Assert.Equal([TeamCompositionIssueKind.NoMan], Kinds("МІКС О", 6, Woman, Woman));
        Assert.Empty(Kinds("МІКС", 6, Man, P(null, null)));             // a sex unknown: nothing judged
        Assert.Equal([TeamCompositionIssueKind.HasMan], Kinds("Ж", 6, Man, Woman));
    }

    [Theory]
    [InlineData("Ч23", 2002, 6, 7, null)]                                   // 23 on the day, 24 tomorrow
    [InlineData("Ч23", 2002, 6, 6, TeamCompositionIssueKind.TooOld)]        // 24 today
    [InlineData("МІКС 45", 1981, 6, 6, null)]                               // 45 today
    [InlineData("МІКС 45", 1981, 6, 7, TeamCompositionIssueKind.TooYoung)]  // 45 tomorrow
    [InlineData("Ч45", 1981, 1, 1, null)]                                   // only the year is known: may be 45
    [InlineData("Ч45", 1982, 1, 1, TeamCompositionIssueKind.TooYoung)]      // 44 at most
    [InlineData("Ч", 2010, 6, 6, null)]                                     // 16 today
    [InlineData("Ч", 2010, 6, 7, TeamCompositionIssueKind.Under16)]
    [InlineData("Ч21", 1950, 5, 5, null)]
    public void AgesAreThoseOnTheDayOfTheStart(string group, int y, int m, int d, TeamCompositionIssueKind? issue)
    {
        var other = group switch { "Ч23" => P(Sex.Male, At(2005, 5, 5)), "Ч" or "Ч21" => Man, _ => P(Sex.Female, At(1970, 5, 5)) };
        var kinds = Kinds(group, 6, P(Sex.Male, At(y, m, d)), other).Where(k => k != TeamCompositionIssueKind.HasMan);
        Assert.Equal(issue is { } i ? [i] : [], kinds);
    }

    [Fact]
    public void ALongRaceNeedsAnAdult()
    {
        var (young, unknown) = (P(Sex.Male, At(2009, 5, 5)), P(Sex.Male, null));
        Assert.Equal([TeamCompositionIssueKind.NoAdult], Kinds("Ч", 12, young, young));
        Assert.Empty(Kinds("Ч", 11, young, young));
        Assert.Empty(Kinds("Ч", 24, young, unknown));
        Assert.Empty(Kinds("Ч", 24, young, Man));
    }

    [Fact]
    public async Task OnTeams_AndInTheReadinessCheck_InsteadOfTheBirthYear()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("rogcomp"), discipline: DisciplineId.Rogaine);
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч23", "31", s => s.TimeLimitSeconds = 24 * 3600);
        await c.SelectAsync();
        var store = Sp.GetRequiredService<IEventStore>();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        // The birth-year window of the name: 2003 and later. Born in December 2002 he is still 23 on the day.
        await store.UpdateGroupAgeWindowAsync(c.Folder, c.Groups["Ч23"].Id, c.Date.Year - 23, null);
        async Task Runner(string name, DateTimeOffset born, string? team, bool guest = false) =>
            await c.AddRunnerAsync(name, "", "81" + name, "Ч23", TimeSpan.FromHours(10), team: team,
                configure: p => { p.BirthDate = born; p.Sex = Sex.Male; }, configureDay: l => l.OutOfCompetition = guest);
        await Runner("Fits", At(c.Date.Year - 24, 12, 31), "A");
        await Runner("Old", At(c.Date.Year - 30, 5, 5), "A");
        await Runner("Guest", At(c.Date.Year - 20, 5, 5), "A", guest: true);
        await Runner("Alone", At(c.Date.Year - 20, 5, 5), "B");

        var teams = (await editor.GetTeamsDataAsync()).Teams.ToDictionary(t => t.Name, t => t.TeamComposition!);
        Assert.Equal([("Old", TeamCompositionIssueKind.TooOld)], teams["A"].Issues.Select(i => (i.Member, i.Kind)));
        Assert.Equal([1], teams["B"].Issues.Select(i => i.Value));

        var issues = (await editor.GetDayReadinessAsync(c.Day(1).Id)).Issues;
        var age = Assert.Single(issues, i => i.Kind == ReadinessKind.BirthYearOutOfGroup);
        Assert.Equal(("Old", "Participants.AgeOnDay.TooOld"), (age.Subject, age.MessageKey));
        var size = Assert.Single(issues, i => i.Kind == ReadinessKind.TeamSize);
        Assert.Equal((ReadinessTarget.RelayTeam, ReadinessSeverity.Warning, "1"), (size.Target, size.Severity, size.Args[0]));
    }
}
