using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>Handicap («Гандикап»): the lag from the earlier days' totals, the whole-second start with the exact lag beside it,
/// the three ways the rest starts, and the lag in the store and the start protocol.</summary>
[Collection(AppCollection.Name)]
public sealed class PursuitTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    private static DrawParticipant P(string name) => new(Guid.NewGuid(), Guid.NewGuid(), name, "", "", "", "", name);

    private static (DrawGroup Group, Dictionary<Guid, DrawTotal> Totals) Setup(params (string Name, TimeSpan? Time)[] members)
    {
        var list = members.Select(m => P(m.Name)).ToList();
        var group = new DrawGroup(Guid.NewGuid(), "Ч21", "31", ["31"], list);
        var totals = new Dictionary<Guid, DrawTotal>();
        for (var i = 0; i < members.Length; i++)
            if (members[i].Time is { } t)
                totals[list[i].LinkId] = new DrawTotal(t, null);
        return (group, totals);
    }

    private static PursuitOptions Opt(PursuitRestMode rest = PursuitRestMode.MinuteBySum) =>
        new(DrawBasis.Time, 1, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(31), rest);

    private static Dictionary<string, PursuitAssignment> Run(DrawGroup g, Dictionary<Guid, DrawTotal> totals, PursuitOptions o, int seed = 1)
    {
        var byLink = g.Members.ToDictionary(m => m.LinkId, m => m.FullName);
        return PursuitDraw.Assign(g.Members, totals, o, T(10, 0), Minute, new Random(seed), DrawSeparationField.None, false)
            .ToDictionary(a => byLink[a.LinkId]);
    }

    [Fact]
    public void LagIsTheSumMinusTheBest_StartCutsTheFractionAndTheGapKeepsIt()
    {
        var best = TimeSpan.FromMinutes(60);
        var lagged = best + new TimeSpan(0, 3, 20) + TimeSpan.FromMilliseconds(600);
        var (g, totals) = Setup(("Leader", best), ("Second", lagged));
        var r = Run(g, totals, Opt());
        Assert.Equal(T(10, 0), r["Leader"].Start);
        Assert.Equal(TimeSpan.Zero, r["Leader"].Gap);
        Assert.Equal(T(10, 3, 20), r["Second"].Start);                       // .6 s dropped
        Assert.Equal(new TimeSpan(0, 3, 20) + TimeSpan.FromMilliseconds(600), r["Second"].Gap);
    }

    [Fact]
    public void EqualTotalsStartTogether()
    {
        var (g, totals) = Setup(("A", TimeSpan.FromMinutes(60)), ("B", TimeSpan.FromMinutes(60)), ("C", TimeSpan.FromMinutes(62)));
        var r = Run(g, totals, Opt());
        Assert.Equal(r["A"].Start, r["B"].Start);
        Assert.Equal(T(10, 2), r["C"].Start);
    }

    [Theory]
    [InlineData(PursuitRestMode.MinuteBySum)]
    [InlineData(PursuitRestMode.Mass)]
    [InlineData(PursuitRestMode.DrawWithInterval)]
    public void BeyondTheMaximumAndWithoutTotal_StartAtTheRestart(PursuitRestMode rest)
    {
        var (g, totals) = Setup(("Lead", TimeSpan.FromMinutes(60)), ("Late", new TimeSpan(1, 34, 10)), ("Later", new TimeSpan(1, 41, 0)),
            ("NoSum1", null), ("NoSum2", null));
        var r = Run(g, totals, Opt(rest));
        Assert.Equal(T(10, 0), r["Lead"].Start);
        Assert.Equal(new TimeSpan(0, 34, 10), r["Late"].Gap);                // full lag even beyond the maximum
        Assert.Equal(new TimeSpan(0, 41, 0), r["Later"].Gap);
        Assert.Null(r["NoSum1"].Gap);
        Assert.Null(r["NoSum2"].Gap);

        var restart = T(10, 31);
        switch (rest)
        {
            case PursuitRestMode.MinuteBySum:
                Assert.Equal(restart, r["Late"].Start);
                Assert.Equal(restart + Minute, r["Later"].Start);
                Assert.Equal([restart + 2 * Minute, restart + 3 * Minute],
                    new[] { r["NoSum1"].Start, r["NoSum2"].Start }.OrderBy(x => x));
                break;
            case PursuitRestMode.Mass:
                Assert.All(new[] { "Late", "Later", "NoSum1", "NoSum2" }, n => Assert.Equal(restart, r[n].Start));
                break;
            default:
                Assert.Equal(
                    [restart, restart + Minute, restart + 2 * Minute, restart + 3 * Minute],
                    new[] { "Late", "Later", "NoSum1", "NoSum2" }.Select(n => r[n].Start).OrderBy(x => x));
                break;
        }
    }

    [Fact]
    public void Points_EveryoneByTheFormula_ZeroToo()
    {
        var list = new[] { "A", "B", "C" }.Select(P).ToList();
        var g = new DrawGroup(Guid.NewGuid(), "Ч21", "31", ["31"], list);
        var totals = new Dictionary<Guid, DrawTotal>
        {
            [list[0].LinkId] = new(null, 100m),
            [list[1].LinkId] = new(null, 90.5m),
            [list[2].LinkId] = new(null, 0m),
        };
        var o = new PursuitOptions(DrawBasis.Points, 2m, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(31), PursuitRestMode.MinuteBySum);
        var r = Run(g, totals, o);
        Assert.Equal(T(10, 0), r["A"].Start);
        Assert.Equal(T(10, 0, 19), r["B"].Start);                            // 9.5 × 2 s = 19 s
        Assert.Equal(TimeSpan.FromSeconds(19), r["B"].Gap);
        Assert.Equal(TimeSpan.FromSeconds(200), r["C"].Gap);                 // 0 points: the largest lag
        Assert.Equal(T(10, 3, 20), r["C"].Start);
    }

    [Fact]
    public void FirstFree_IsTheLaterOfThePursuitAndTheRestart()
    {
        var (g, totals) = Setup(("Lead", TimeSpan.FromMinutes(60)), ("B", TimeSpan.FromMinutes(63)), ("Late", TimeSpan.FromMinutes(100)));
        var o = Opt();
        var plan = PursuitDraw.MakePlan(g.Members, totals, o);
        Assert.Single(plan.Beyond);
        Assert.Equal(T(10, 32), PursuitDraw.FirstFree(plan, o, T(10, 0), Minute));           // restart 10:31 + 1 rest
        var none = PursuitDraw.MakePlan(g.Members.Take(2).ToList(), totals, o);
        Assert.Equal(T(10, 4), PursuitDraw.FirstFree(none, o, T(10, 0), Minute));             // 10:03 + interval
    }

    [Fact]
    public void ADayInAnotherGroupGivesNoTotal()
    {
        var g = new DrawGroup(Guid.NewGuid(), "Ч21", "31", ["31"], [P("A"), P("B")]);
        var d1 = Guid.NewGuid();
        var other = Guid.NewGuid();
        var st = new DrawStandings(new Dictionary<Guid, IReadOnlyDictionary<Guid, DrawDayStanding>>
        {
            [g.Members[0].ParticipantId] = new Dictionary<Guid, DrawDayStanding> { [d1] = new(g.GroupId, FinishStatus.Ok, T(1, 0), null, 1) },
            [g.Members[1].ParticipantId] = new Dictionary<Guid, DrawDayStanding> { [d1] = new(other, FinishStatus.Ok, T(1, 5), null, 1) },
        }, new Dictionary<Guid, decimal>(), d1);
        var totals = DrawRatings.Totals(g, st, [d1], DrawBasis.Time);
        Assert.Single(totals);
        Assert.True(totals.ContainsKey(g.Members[0].LinkId));
    }

    // ---- The lag in the store, the draws and the start protocol --------------------------------------------

    [Fact]
    public async Task TheGapIsStoredWithTheStart_NewDrawAndMassStartClearIt_ManualOrderKeepsIt()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("pursuit"));
        await c.AddControlsAsync(1, "31", "32");
        await c.AddGroupAsync("Ч21", "31 32");
        await c.AddRunnerAsync("Lead", "1", "901", "Ч21");
        await c.AddRunnerAsync("Lag", "2", "902", "Ч21");
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var day = c.Day(1).Id;

        async Task<Dictionary<string, TimeSpan?>> Gaps() =>
            (await editor.GetStartProtocolDataAsync(day)).Groups.Single().Rows.ToDictionary(r => r.FullName, r => r.HandicapGap);

        var lead = (await c.GetLinkAsync("Lead", 1)).Id;
        var lag = (await c.GetLinkAsync("Lag", 1)).Id;
        var exact = new TimeSpan(0, 3, 20) + TimeSpan.FromMilliseconds(600);
        await editor.SaveDrawStartTimesAsync([new DrawStartAssignment(lead, T(10, 0), TimeSpan.Zero), new DrawStartAssignment(lag, T(10, 3, 20), exact)]);
        Assert.Equal(exact, (await Gaps())["Lag"]);

        // A manual re-ordering of the minutes keeps the lag.
        await editor.SaveDrawStartTimesAsync([new DrawStartAssignment(lag, T(10, 5), KeepGap: true)]);
        Assert.Equal(exact, (await Gaps())["Lag"]);

        // A plain draw clears it.
        await editor.SaveDrawStartTimesAsync([new DrawStartAssignment(lag, T(10, 6))]);
        Assert.Null((await Gaps())["Lag"]);

        await editor.SaveDrawStartTimesAsync([new DrawStartAssignment(lag, T(10, 3, 20), exact)]);
        await editor.ApplyMassStartAsync(day, [new MassStartAssignment(c.Groups["Ч21"].Id, T(11, 0))]);
        Assert.All((await Gaps()).Values, v => Assert.Null(v));
    }

    [Fact]
    public async Task StartProtocol_HandicapGapColumn_ShowsPlusMinutesAndIsOffInOldTemplates()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("pursuitproto"));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч21", "31");
        await c.AddRunnerAsync("Lead", "1", "901", "Ч21", T(10, 0));
        await c.AddRunnerAsync("Lag", "2", "902", "Ч21", T(10, 3, 20));
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        await editor.SaveDrawStartTimesAsync([
            new DrawStartAssignment((await c.GetLinkAsync("Lag", 1)).Id, T(10, 3, 20), new TimeSpan(0, 3, 20) + TimeSpan.FromMilliseconds(600))]);
        var data = await editor.GetStartProtocolDataAsync(c.Day(1).Id);
        var builder = Sp.GetRequiredService<IStartProtocolBuilder>();
        var labels = Labels.Make<StartProtocolLabels>() with
        {
            ColumnHeaders = Enum.GetValues<StartProtocolColumn>().ToDictionary(x => x, x => x.ToString()),
        };

        var settings = StartProtocolSettings.Default(StartProtocolKind.Regular);
        Assert.DoesNotContain("HandicapGap", builder.Build(data, settings, StartProtocolKind.Regular, labels).ColumnHeaders);
        settings.Columns.Single(x => x.Column == StartProtocolColumn.HandicapGap).Visible = true;
        var doc = builder.Build(data, settings, StartProtocolKind.Regular, labels);
        var col = doc.ColumnHeaders.ToList().IndexOf("HandicapGap");
        var name = doc.ColumnHeaders.ToList().IndexOf("FullName");
        var rows = doc.Sections.Single().Rows.ToDictionary(r => r.Cells[name], r => r.Cells[col]);
        Assert.Equal("", rows["Lead"]);
        Assert.Equal("+3:20", rows["Lag"]);

        // A template saved before the column existed lacks the enum value: the defaults supply it, hidden.
        var old = new StartProtocolSettings { Columns = [new() { Column = StartProtocolColumn.FullName, Visible = true }] };
        Assert.DoesNotContain("HandicapGap", builder.Build(data, old, StartProtocolKind.Regular, labels).ColumnHeaders);
    }
}
