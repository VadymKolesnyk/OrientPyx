using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>Seeding («Посів»): ratings from the earlier days, the strict order with the best starting last, the unseeded
/// first by the ordinary draw, and the ordinary draw left bitwise as it was.</summary>
[Collection(AppCollection.Name)]
public sealed class SeedingTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static IStartDrawService Draw => Sp.GetRequiredService<IStartDrawService>();
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static DrawParticipant P(string name) =>
        new(Guid.NewGuid(), Guid.NewGuid(), name, "", "", "", "", name);

    private static DrawGroup G(string[] names, bool individual = true) =>
        new(Guid.NewGuid(), "Ч21", "31", ["31"], names.Select(P).ToList(), IsIndividual: individual);

    private static List<string> Order(DrawGroup g, IReadOnlyList<DrawStartAssignment> a)
    {
        var byLink = g.Members.ToDictionary(m => m.LinkId, m => m.FullName);
        return a.OrderBy(x => x.StartTime).Select(x => byLink[x.LinkId]).ToList();
    }

    private static Dictionary<Guid, double> Ranks(DrawGroup g, params (string Name, double Rank)[] ratings) =>
        ratings.ToDictionary(r => g.Members.Single(m => m.FullName == r.Name).LinkId, r => r.Rank);

    private static DrawStandings Standings(DrawGroup g, Guid prev, Dictionary<string, Dictionary<Guid, DrawDayStanding>> byName,
        Dictionary<string, decimal>? fields = null) =>
        new(byName.ToDictionary(kv => g.Members.Single(m => m.FullName == kv.Key).ParticipantId,
                kv => (IReadOnlyDictionary<Guid, DrawDayStanding>)kv.Value),
            (fields ?? []).ToDictionary(kv => g.Members.Single(m => m.FullName == kv.Key).ParticipantId, kv => kv.Value),
            prev);

    [Fact]
    public void WithoutSeeding_TheDrawIsTheSameShuffleAsBefore()
    {
        var names = Enumerable.Range(1, 12).Select(i => "R" + i).ToArray();
        var g = G(names);
        foreach (var seed in new[] { 1, 7, 42 })
        {
            // The reference: the plain Fisher–Yates of the draw.
            var expected = g.Members.ToList();
            var random = new Random(seed);
            for (var i = expected.Count - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (expected[i], expected[j]) = (expected[j], expected[i]);
            }

            Assert.Equal(expected.Select(m => m.FullName), Order(g, Draw.Draw([[g]], TimeSpan.Zero, Minute, DrawSeparationField.None, seed: seed)));
            Assert.Equal(expected.Select(m => m.FullName),
                Order(g, Draw.DrawClassic([new ClassicDrawGroup(g, TimeSpan.Zero, Minute)], DrawSeparationField.None, seed)));
            Assert.Equal(expected.Select(m => m.FullName),
                Order(g, Draw.DrawClassic([new ClassicDrawGroup(g, TimeSpan.Zero, Minute, DrawMethod.Draw)], DrawSeparationField.None, seed)));
        }
    }

    [Fact]
    public void SeedCount_SeedsTheBestLastAndTheRestFirst()
    {
        var g = G(["A", "B", "C", "D", "E"]);
        var ratings = Ranks(g, ("A", 1), ("B", 2), ("C", 3), ("D", 4), ("E", 5));
        for (var seed = 1; seed <= 20; seed++)
        {
            var order = Order(g, Draw.DrawClassic(
                [new ClassicDrawGroup(g, TimeSpan.Zero, Minute, DrawMethod.Seeded, ratings, SeedCount: 2)], DrawSeparationField.None, seed));
            Assert.Equal(["B", "A"], order.Skip(3));
            Assert.Equivalent(new[] { "C", "D", "E" }, order.Take(3));
        }
    }

    [Fact]
    public void BlankCount_SeedsEveryoneRatedStrictly_UnratedStartFirst()
    {
        var g = G(["A", "B", "C", "D", "X"]);
        var ratings = Ranks(g, ("A", 3), ("B", 1), ("C", 2), ("D", 4));
        var order = Order(g, Draw.DrawClassic(
            [new ClassicDrawGroup(g, TimeSpan.Zero, Minute, DrawMethod.Seeded, ratings)], DrawSeparationField.None, 5));
        Assert.Equal(["X", "D", "A", "C", "B"], order);
    }

    [Fact]
    public void EqualRatings_StandInRandomOrderAmongThemselves()
    {
        var g = G(["A", "B", "C"]);
        var ratings = Ranks(g, ("A", 1), ("B", 1), ("C", 2));
        var seen = new HashSet<string>();
        for (var seed = 1; seed <= 40; seed++)
        {
            var order = Order(g, Draw.DrawClassic(
                [new ClassicDrawGroup(g, TimeSpan.Zero, Minute, DrawMethod.Seeded, ratings)], DrawSeparationField.None, seed));
            Assert.Equal("A", order.Contains("A") ? "A" : "");
            Assert.Equal("C", order[0]);                       // the weaker first
            seen.Add(string.Join("", order));
        }
        Assert.Equal(2, seen.Count);                           // CAB and CBA both occur
    }

    [Fact]
    public void LanesDraw_SeedsIndividualGroupsOnly()
    {
        var ind = G(["A", "B", "C"]);
        var team = G(["T1", "T2", "T3"], individual: false);
        var ratings = Ranks(ind, ("A", 1), ("B", 2), ("C", 3));
        foreach (var m in team.Members)
            ratings[m.LinkId] = 1;
        var a = Draw.Draw([[ind], [team]], TimeSpan.Zero, Minute, DrawSeparationField.None, seed: 3, ratings: ratings);
        Assert.Equal(["C", "B", "A"], Order(ind, a.Where(x => ind.Members.Any(m => m.LinkId == x.LinkId)).ToList()));
        var plain = Draw.Draw([[ind], [team]], TimeSpan.Zero, Minute, DrawSeparationField.None, seed: 3);
        // The team group draws exactly as without seeding (the random sequence is consumed in the same way up to it).
        var teamPlain = Order(team, plain.Where(x => team.Members.Any(m => m.LinkId == x.LinkId)).ToList());
        var teamSeeded = Order(team, a.Where(x => team.Members.Any(m => m.LinkId == x.LinkId)).ToList());
        Assert.Equal(3, teamSeeded.Count);
        Assert.Equivalent(teamPlain, teamSeeded);
    }

    [Fact]
    public void ClassicDraw_ARelayOrTeamGroupStaysOnTheDrawWhateverTheMethod()
    {
        var team = G(["T1", "T2", "T3", "T4"], individual: false);
        var ratings = Ranks(team, ("T1", 1), ("T2", 2), ("T3", 3), ("T4", 4));
        var seeded = Order(team, Draw.DrawClassic(
            [new ClassicDrawGroup(team, TimeSpan.Zero, Minute, DrawMethod.Seeded, ratings)], DrawSeparationField.None, 9));
        var plain = Order(team, Draw.DrawClassic([new ClassicDrawGroup(team, TimeSpan.Zero, Minute)], DrawSeparationField.None, 9));
        Assert.Equal(plain, seeded);
    }

    // ---- Ratings -------------------------------------------------------------------------------------------

    private static DrawDayStanding S(Guid group, int? place, TimeSpan? time = null, decimal? points = null,
        FinishStatus status = FinishStatus.Ok) => new(group, status, time, points, place);

    [Fact]
    public void PreviousDayPlace_IgnoresTheCheckboxesAndOtherGroups()
    {
        var g = G(["A", "B", "C"]);
        var d1 = Guid.NewGuid();
        var d2 = Guid.NewGuid();
        var st = Standings(g, d2, new()
        {
            ["A"] = new() { [d1] = S(g.GroupId, 1), [d2] = S(g.GroupId, 3) },
            ["B"] = new() { [d2] = S(g.GroupId, 1) },
            ["C"] = new() { [d2] = S(Guid.NewGuid(), 2) },        // ran another group that day: no rating
        });
        var r = DrawRatings.For(g, st, new SeedingSettings { Source = SeedSource.PreviousDayPlace, DayIds = [d1] });
        Assert.Equal(2, r.Count);
        Assert.Equal(3, r[g.Members[0].LinkId].Rank);
        Assert.Equal(1, r[g.Members[1].LinkId].Rank);
    }

    [Fact]
    public void DaysPlace_ByTime_NeedsOkOnEveryChosenDaySameGroup()
    {
        var g = G(["A", "B", "C", "D"]);
        var d1 = Guid.NewGuid();
        var d2 = Guid.NewGuid();
        var m = (int s) => TimeSpan.FromMinutes(s);
        var st = Standings(g, d2, new()
        {
            ["A"] = new() { [d1] = S(g.GroupId, 1, m(30)), [d2] = S(g.GroupId, 2, m(32)) },     // 62
            ["B"] = new() { [d1] = S(g.GroupId, 2, m(31)), [d2] = S(g.GroupId, 1, m(30)) },     // 61
            ["C"] = new() { [d1] = S(g.GroupId, 3, m(40)) },                                    // missed day 2
            ["D"] = new() { [d1] = S(g.GroupId, null, null, null, FinishStatus.Mp), [d2] = S(g.GroupId, 3, m(33)) },
        });
        var r = DrawRatings.For(g, st, new SeedingSettings { Source = SeedSource.DaysPlace, Basis = DrawBasis.Time, DayIds = [d1, d2] });
        Assert.Equal(2, r.Count);
        Assert.Equal(1, r[g.Members[1].LinkId].Rank);
        Assert.Equal(2, r[g.Members[0].LinkId].Rank);
    }

    [Fact]
    public void DaysPlace_ByPoints_MissedDayCountsZero_TiesSharePlace()
    {
        var g = G(["A", "B", "C", "D"]);
        var d1 = Guid.NewGuid();
        var d2 = Guid.NewGuid();
        var st = Standings(g, d2, new()
        {
            ["A"] = new() { [d1] = S(g.GroupId, 1, null, 100m), [d2] = S(g.GroupId, 2, null, 90m) },    // 190
            ["B"] = new() { [d1] = S(g.GroupId, 2, null, 95m) },                                         // 95 (missed day 2)
            ["C"] = new() { [d1] = S(g.GroupId, 3, null, 90m), [d2] = S(g.GroupId, 3, null, 5m) },       // 95
        });
        var r = DrawRatings.For(g, st, new SeedingSettings { Source = SeedSource.DaysPlace, Basis = DrawBasis.Points, DayIds = [d1, d2] });
        Assert.Equal(3, r.Count);                                // D has no result on any chosen day: unrated
        Assert.Equal(1, r[g.Members[0].LinkId].Rank);
        Assert.Equal(2, r[g.Members[1].LinkId].Rank);
        Assert.Equal(2, r[g.Members[2].LinkId].Rank);
    }

    [Fact]
    public void PointsSum_MoreIsStronger_AndFieldDirectionIsASetting()
    {
        var g = G(["A", "B"]);
        var d1 = Guid.NewGuid();
        var st = Standings(g, d1, new()
        {
            ["A"] = new() { [d1] = S(g.GroupId, 2, null, 80m) },
            ["B"] = new() { [d1] = S(g.GroupId, 1, null, 100m) },
        }, new() { ["A"] = 7m, ["B"] = 3m });

        var pts = DrawRatings.For(g, st, new SeedingSettings { Source = SeedSource.PointsSum, DayIds = [d1] });
        Assert.True(pts[g.Members[1].LinkId].Rank < pts[g.Members[0].LinkId].Rank);

        var high = DrawRatings.For(g, st, new SeedingSettings { Source = SeedSource.Field, HigherIsStronger = true });
        Assert.True(high[g.Members[0].LinkId].Rank < high[g.Members[1].LinkId].Rank);
        var low = DrawRatings.For(g, st, new SeedingSettings { Source = SeedSource.Field, HigherIsStronger = false });
        Assert.True(low[g.Members[1].LinkId].Rank < low[g.Members[0].LinkId].Rank);
    }

    // ---- From a real two-day competition ------------------------------------------------------------------

    [Fact]
    public async Task Standings_ComeFromTheEarlierDaysResults_AndSeedTheNextDay()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("seed"), dayCount: 2);
        await c.AddControlsAsync(1, "31", "32");
        await c.AddControlsAsync(2, "31", "32");
        await c.AddGroupAsync("Ч21", "31 32");
        foreach (var (name, num, chip) in new[] { ("Slow", "1", "901"), ("Fast", "2", "902"), ("Mid", "3", "903"), ("Absent", "4", "904") })
            await c.AddRunnerAsync(name, num, chip, "Ч21");
        await c.AddReadoutAsync(1, "901", "31 32", BuilderStart, BuilderStart + TimeSpan.FromMinutes(40));
        await c.AddReadoutAsync(1, "902", "31 32", BuilderStart, BuilderStart + TimeSpan.FromMinutes(30));
        await c.AddReadoutAsync(1, "903", "31 32", BuilderStart, BuilderStart + TimeSpan.FromMinutes(35));
        await c.SelectAsync(2);

        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var standings = await editor.GetDrawStandingsAsync(c.Day(2).Id, [], null);
        Assert.Equal(c.Day(1).Id, standings.PreviousDayId);

        var prep = await editor.GetDrawPrepDataAsync(c.Day(2).Id);
        var group = Assert.Single(prep.Groups);
        Assert.True(group.IsIndividual);
        var ratings = DrawRatings.For(group, standings, new SeedingSettings { Source = SeedSource.PreviousDayPlace });
        Assert.Equal(3, ratings.Count);                          // Absent has no place

        var order = Draw.DrawClassic(
            [new ClassicDrawGroup(group, TimeSpan.Zero, Minute, DrawMethod.Seeded,
                ratings.ToDictionary(kv => kv.Key, kv => kv.Value.Rank))], DrawSeparationField.None, 1);
        var byLink = group.Members.ToDictionary(m => m.LinkId, m => m.FullName);
        Assert.Equal(["Absent", "Slow", "Mid", "Fast"], order.OrderBy(a => a.StartTime).Select(a => byLink[a.LinkId]));
    }

    private static readonly TimeSpan BuilderStart = new(10, 0, 0);
}
