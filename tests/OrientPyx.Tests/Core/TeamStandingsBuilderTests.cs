using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The overall team standings' arithmetic (<see cref="TeamStandingsBuilder"/>, docs/team-standings-plan.md §3.3) on hand-made
/// data: the best n individual results + the best N team results per day, the team made of the region and «№ команди»,
/// «збірні» team results, the tie-breaks, a team without a counted point, the warnings.
/// </summary>
public sealed class TeamStandingsBuilderTests
{
    private static readonly Guid Kyiv = Guid.NewGuid();
    private static readonly Guid Odesa = Guid.NewGuid();
    private static readonly Guid Lviv = Guid.NewGuid();
    private static readonly Guid Day1 = Guid.NewGuid();
    private static readonly Guid Day2 = Guid.NewGuid();
    private static readonly Guid M21 = Guid.NewGuid();
    private static readonly Guid W21 = Guid.NewGuid();
    private static readonly Guid Relay = Guid.NewGuid();
    private static readonly Guid Open = Guid.NewGuid();

    private readonly Dictionary<Guid, TeamStandingsPerson> _people = [];

    private Guid Person(string name, Guid? region, int? number = null)
    {
        var id = Guid.NewGuid();
        var regionName = region == Kyiv ? "м.Київ" : region == Odesa ? "Одеська" : region == Lviv ? "Львівська" : "";
        _people[id] = new TeamStandingsPerson(id, name, 1990, region, regionName, null, "", null, "", number, Sex.Male);
        return id;
    }

    private static TeamStandingsEntry Ok(Guid person, int place, decimal points) => new(person, place, FinishStatus.Ok, points, false);

    private static TeamStandingsSection Individual(Guid group, string name, params TeamStandingsEntry[] entries) =>
        new(group, name, CompetitorModel.Individual, HasPointsRule: true, entries, []);

    private static TeamStandingsSection Relays(Guid group, string name, params TeamStandingsTeamEntry[] teams) =>
        new(group, name, CompetitorModel.TeamWithLegs, HasPointsRule: true, [], teams);

    private static TeamStandingsTeamEntry RelayTeam(string name, int place, decimal points, params Guid[] members) =>
        new(name, null, place, points, FinishStatus.Ok, false, members);

    private TeamStandingsData Data(params TeamStandingsDayData[] days) =>
        new(days, [new(M21, "Ч21Е", 0), new(W21, "Ж21Е", 1), new(Relay, "Ч21", 2), new(Open, "OPEN", 3)], _people, ProtocolOfficialsData.None);

    private static TeamStanding Standing(int individual = 2, int team = 1, TeamTieBreak tie = TeamTieBreak.PlacesSequence, params Guid[] days) => new()
    {
        Name = "Тест",
        GroupIds = [M21, W21, Relay],
        Days = (days.Length > 0 ? days : [Day1]).Select((d, i) => new TeamStandingDay { DayId = d, DayNumber = i + 1 }).ToList(),
        IndividualCount = individual,
        TeamResultCount = team,
        TieBreak = tie,
    };

    private static TeamStandingTeam Team(TeamStandingResult result, string label) => result.Teams.Single(t => t.Name == label);

    [Fact]
    public void BestIndividualResultsPerTeamCount_TheRestAreShownNotCounted()
    {
        var k1 = Person("К1", Kyiv); var k2 = Person("К2", Kyiv); var k3 = Person("К3", Kyiv);
        var o1 = Person("О1", Odesa);
        var none = Person("Без регіону", null);
        var data = Data(new TeamStandingsDayData(Day1, 1, null,
        [
            Individual(M21, "Ч21Е", Ok(o1, 1, 100), Ok(k1, 2, 90), Ok(k2, 3, 80), Ok(none, 4, 70)),
            Individual(W21, "Ж21Е", Ok(k3, 1, 100), new TeamStandingsEntry(o1, null, FinishStatus.Dsq, null, false)),
            Individual(Open, "OPEN", Ok(o1, 1, 500)),   // not a group of the standing
        ]));

        var result = new TeamStandingsBuilder().Build(Standing(individual: 2), data);

        var kyiv = Team(result, "м.Київ");
        Assert.Equal(190m, kyiv.Total);                                 // 100 + 90 (two best); 80 shown, not counted
        Assert.Equal(1, kyiv.Place);
        Assert.Equal([190m], kyiv.DayTotals);
        var k2Cell = kyiv.Members.Single(m => m.FullName == "К2").Days[0]!;
        Assert.False(k2Cell.Counted);
        Assert.Equal(80m, k2Cell.Points);
        Assert.True(kyiv.Members.Single(m => m.FullName == "К3").Days[0]!.Counted);
        Assert.Equal(100m, Team(result, "Одеська").Total);
        Assert.Equal(2, Team(result, "Одеська").Place);
        Assert.Equal(2, result.Teams.Count);                            // nobody without a region makes a team
    }

    [Fact]
    public void TeamNumber_SplitsTheRegion_ABlankNumberIsATeamOfItsOwn()
    {
        var a = Person("А", Kyiv); var b = Person("Б", Kyiv, 1); var c = Person("В", Kyiv, 8);
        var data = Data(new TeamStandingsDayData(Day1, 1, null, [Individual(M21, "Ч21Е", Ok(a, 1, 10), Ok(b, 2, 9), Ok(c, 3, 8))]));

        var withNumbers = new TeamStandingsBuilder().Build(Standing(), data);
        Assert.Equal(["м.Київ", "м.Київ 1", "м.Київ 8"], withNumbers.Teams.Select(t => t.Name));

        var standing = Standing();
        standing.UseTeamNumber = false;
        var whole = new TeamStandingsBuilder().Build(standing, data);
        Assert.Equal(19m, Assert.Single(whole.Teams).Total);
    }

    [Fact]
    public void TeamResults_CountWhenEveryMemberIsOfTheTeam_TheBestNPerDay()
    {
        var k1 = Person("К1", Kyiv); var k2 = Person("К2", Kyiv); var k3 = Person("К3", Kyiv); var k4 = Person("К4", Kyiv);
        var o1 = Person("О1", Odesa); var o2 = Person("О2", Odesa);
        var data = Data(new TeamStandingsDayData(Day1, 1, null,
        [
            Relays(Relay, "Ч21",
                RelayTeam("Київ-1", 1, 300, k1, k2),
                RelayTeam("Київ-2", 3, 200, k3, k4),
                RelayTeam("Збірна", 2, 250, k1, o1),      // two regions: gives nothing
                RelayTeam("Одеса", 4, 150, o1, o2)),
        ]));

        var result = new TeamStandingsBuilder().Build(Standing(team: 1), data);

        var kyiv = Team(result, "м.Київ");
        Assert.Equal(300m, kyiv.Total);
        Assert.Equal([true, false], kyiv.TeamResults.Select(t => t.Counted));
        Assert.Equal(["Київ-1", "Київ-2"], kyiv.TeamResults.Select(t => t.Name));
        Assert.Equal(4, kyiv.Members.Count);                            // the relay runners are the team's people
        Assert.Equal(150m, Team(result, "Одеська").Total);
        var mixed = Assert.Single(result.MixedTeams);
        Assert.Equal("Збірна", mixed.Name);
        Assert.Equal(["м.Київ", "Одеська"], mixed.Teams);

        // No team results in the standing (the juniors): the relays give nothing; their runners are still the teams' people.
        var individualOnly = new TeamStandingsBuilder().Build(Standing(team: 0), data);
        Assert.Empty(individualOnly.MixedTeams);
        Assert.All(individualOnly.Teams, t => Assert.Equal(0m, t.Total));
        Assert.Equal(4, Team(individualOnly, "м.Київ").Members.Count);
    }

    [Fact]
    public void DaysAddUp_AndATeamWithoutAPointIsLastWithNoPlace()
    {
        var k1 = Person("К1", Kyiv); var o1 = Person("О1", Odesa); var l1 = Person("Л1", Lviv);
        var data = Data(
            new TeamStandingsDayData(Day1, 1, null, [Individual(M21, "Ч21Е", Ok(k1, 1, 50), Ok(o1, 2, 40),
                new TeamStandingsEntry(l1, null, FinishStatus.Dnf, null, false))]),
            new TeamStandingsDayData(Day2, 2, null, [Individual(M21, "Ч21Е", Ok(o1, 1, 50), Ok(k1, 2, 40))]));

        var result = new TeamStandingsBuilder().Build(Standing(days: [Day2, Day1]), data);

        Assert.Equal([Day2, Day1], result.Days.Select(d => d.DayId));   // the standing's column order
        Assert.Equal([40m, 50m], Team(result, "м.Київ").DayTotals);
        Assert.Equal("Львівська", result.Teams[^1].Name);
        Assert.Equal([1, 1, (int?)null], result.Teams.Select(t => t.Place));   // 90 each, no tie-break decides
        Assert.Equal(0m, Team(result, "Львівська").Total);
    }

    [Fact]
    public void TieBreaks_PlacesThenTeamResults()
    {
        var k1 = Person("К1", Kyiv); var k2 = Person("К2", Kyiv);
        var o1 = Person("О1", Odesa); var o2 = Person("О2", Odesa);
        var data = Data(new TeamStandingsDayData(Day1, 1, null,
        [
            // 100 each: Kyiv has a 1st and a 3rd place, Odesa two 2nd places.
            Individual(M21, "Ч21Е", Ok(k1, 1, 60), Ok(o1, 2, 50), Ok(k2, 3, 40)),
            Individual(W21, "Ж21Е", Ok(o2, 2, 50)),
            // Odesa wins a relay, Kyiv is 2nd (same points: a rule giving both 30).
            Relays(Relay, "Ч21", RelayTeam("Одеса", 1, 30, o1, o2), RelayTeam("Київ", 2, 30, k1, k2)),
        ]));

        var byPlaces = new TeamStandingsBuilder().Build(Standing(team: 1, tie: TeamTieBreak.PlacesSequence), data);
        Assert.Equal(["м.Київ", "Одеська"], byPlaces.Teams.Select(t => t.Name));
        Assert.Equal([1, 2], byPlaces.Teams.Select(t => t.Place!.Value));

        var byTeamResults = new TeamStandingsBuilder().Build(Standing(team: 1, tie: TeamTieBreak.TeamResultsThenIndividual), data);
        Assert.Equal(["Одеська", "м.Київ"], byTeamResults.Teams.Select(t => t.Name));

        // On another day only: nothing there tells them apart — a shared place.
        var standing = Standing(team: 1, tie: TeamTieBreak.PlacesSequenceOnDay, days: [Day1, Day2]);
        standing.TieBreakDayId = Day2;
        var onDay = new TeamStandingsBuilder().Build(standing, Data(data.Days[0], new TeamStandingsDayData(Day2, 2, null, [])));
        Assert.Equal([1, 1], onDay.Teams.Select(t => t.Place!.Value));
    }

    [Fact]
    public void Warnings_GroupWithoutRule_AndATooLargeTeam()
    {
        var k1 = Person("К1", Kyiv); var k2 = Person("К2", Kyiv); var k3 = Person("К3", Kyiv);
        var data = Data(new TeamStandingsDayData(Day1, 1, null,
        [
            Individual(M21, "Ч21Е", Ok(k1, 1, 10), Ok(k2, 2, 9)),
            new TeamStandingsSection(W21, "Ж21Е", CompetitorModel.Individual, HasPointsRule: false,
                [new TeamStandingsEntry(k3, 1, FinishStatus.Ok, null, false)], []),
        ]));
        var standing = Standing();
        standing.MaxMembers = 2;

        var result = new TeamStandingsBuilder().Build(standing, data);

        Assert.Contains(new TeamStandingWarning(TeamStandingWarningKind.GroupWithoutRule, "Ж21Е", 1), result.Warnings);
        var kyiv = Team(result, "м.Київ");
        Assert.Contains(new TeamStandingWarning(TeamStandingWarningKind.TooManyMembers, "м.Київ", Count: 3, TeamId: kyiv.Key.Id),
            result.Warnings);
    }

    [Fact]
    public void ATooLargeTeam_IsOutOfCompetition_TheOthersCloseUp_UnlessKeptIn()
    {
        var k1 = Person("К1", Kyiv); var k2 = Person("К2", Kyiv); var k3 = Person("К3", Kyiv);
        var o1 = Person("О1", Odesa); var l1 = Person("Л1", Lviv);
        var data = Data(new TeamStandingsDayData(Day1, 1, null,
            [Individual(M21, "Ч21Е", Ok(k1, 1, 100), Ok(k2, 2, 90), Ok(o1, 3, 80), Ok(l1, 4, 70), Ok(k3, 5, 60))]));
        var standing = Standing(individual: 2);
        standing.MaxMembers = 2;

        var result = new TeamStandingsBuilder().Build(standing, data);

        // At the end of the list, with no place; the others take places 1, 2 without it.
        Assert.Equal(["Одеська", "Львівська", "м.Київ"], result.Teams.Select(t => t.Name));
        Assert.Equal([1, 2, (int?)null], result.Teams.Select(t => t.Place));
        Assert.True(result.Teams[2].OutOfCompetition);
        Assert.Equal(190m, result.Teams[2].Total);

        // «поза конкурсом» ticked off on the page: the team competes.
        standing.OversizedInCompetition = [result.Teams[2].Key.Id];
        var keptIn = new TeamStandingsBuilder().Build(standing, data);
        Assert.Equal([1, 2, 3], keptIn.Teams.Select(t => t.Place!.Value));
        Assert.False(keptIn.Teams[0].OutOfCompetition);
        Assert.Single(keptIn.Warnings, w => w.Kind == TeamStandingWarningKind.TooManyMembers);   // still warned about
    }

    [Fact]
    public void TeamResultPoints_AreSharedEquallyAmongTheRunners()
    {
        var k1 = Person("К1", Kyiv); var k2 = Person("К2", Kyiv); var k3 = Person("К3", Kyiv);
        var k4 = Person("К4", Kyiv); var k5 = Person("К5", Kyiv);
        var o1 = Person("О1", Odesa);
        var data = Data(new TeamStandingsDayData(Day1, 1, null,
        [
            Relays(Relay, "Ч21",
                RelayTeam("Київ-1", 1, 100, k1, k2, k3),
                RelayTeam("Збірна", 2, 60, k4, o1),       // two regions: no points for anybody
                RelayTeam("Київ-2", 3, 40, k5)),          // the second Kyiv team: shown, not counted
        ]));

        var result = new TeamStandingsBuilder().Build(Standing(team: 1), data);

        var kyiv = Team(result, "м.Київ");
        Assert.Equal(100m, kyiv.Total);
        Assert.Equal(100m, kyiv.Members.Sum(m => m.CountedPoints));
        TeamStandingCell Cell(Guid id) => kyiv.Members.Single(m => m.ParticipantId == id).Days[0]!;
        Assert.Equal([33.34m, 33.33m, 33.33m], new[] { k1, k2, k3 }.Select(id => Cell(id).Points!.Value));
        Assert.All(new[] { k1, k2, k3 }, id => Assert.True(Cell(id) is { TeamShare: true, Counted: true, Group: "Ч21", Place: 1 }));
        Assert.True(Cell(k4) is { TeamShare: true, Points: null, Counted: false, Place: 2 });
        Assert.True(Cell(k5) is { TeamShare: true, Points: 40m, Counted: false });
    }

    [Theory]
    [InlineData(100, 3, "33.34,33.33,33.33")]
    [InlineData(30, 2, "15,15")]
    [InlineData(0.05, 4, "0.02,0.01,0.01,0.01")]
    [InlineData(7, 1, "7")]
    public void Shares_AddUpToThePoints_ToTheCent(decimal points, int runners, string expected)
    {
        var shares = TeamStandingsBuilder.Shares(points, runners);

        Assert.Equal(expected.Split(',').Select(s => decimal.Parse(s, System.Globalization.CultureInfo.InvariantCulture)), shares);
        Assert.Equal(points, shares.Sum());
    }

    [Fact]
    public void Points_AreCountedWithTwoDecimals()
    {
        var k1 = Person("К1", Kyiv); var k2 = Person("К2", Kyiv);
        var data = Data(new TeamStandingsDayData(Day1, 1, null, [Individual(M21, "Ч21Е", Ok(k1, 1, 33.3333m), Ok(k2, 2, 33.3366m))]));

        var result = new TeamStandingsBuilder().Build(Standing(), data);

        Assert.Equal(66.67m, Assert.Single(result.Teams).Total);
    }

    [Fact]
    public void Settings_Reconcile_AddsNewDaysCountedAndDropsRemovedOnes()
    {
        var settings = new TeamStandingsSettings { Standings = [Standing(days: [Day2, Day1])] };
        settings.Standings[0].Days[0].Counted = false;
        var day3 = Guid.NewGuid();

        settings.Reconcile([new EventDayRef(Day1, 1), new EventDayRef(day3, 3)]);

        Assert.Equal([(Day1, 1, true), (day3, 3, true)], settings.Standings[0].Days.Select(d => (d.DayId, d.DayNumber, d.Counted)));
    }

    [Fact]
    public void GroupList_IsInNaturalOrder_AgeSumsAfterAges()
    {
        string[] names = ["Ч105", "Ж200", "Ж105", "Ж10", "Ж21Е", "Ж65", "Ж21", "Ж12", "Ж21А", "Ч10", "Ж135", "Ж35"];

        var sorted = names.OrderBy(n => n, OrientPyx.BusinessLogic.Services.Text.NaturalText.Comparer).ToList();

        Assert.Equal(["Ж10", "Ж12", "Ж21", "Ж21А", "Ж21Е", "Ж35", "Ж65", "Ж105", "Ж135", "Ж200", "Ч10", "Ч105"], sorted);
    }
}
