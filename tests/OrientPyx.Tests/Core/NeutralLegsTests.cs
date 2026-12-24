using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «Віднятий час на перегонах» (<c>GroupDaySettings.NeutralLegs</c>): a removed leg's time is left out of the result, the controls
/// stay required, a missing «проблемний» end stretches the leg to the nearest punch, the time limit is judged on the net
/// time. The test read-outs space the punches evenly between the start and the finish.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class NeutralLegsTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    [Fact]
    public void Parse_Format_RoundTrip()
    {
        var legs = NeutralLegList.Parse(" 45>52  >31 61> 45>52 junk ");
        Assert.Equal([new NeutralLeg("45", "52"), new NeutralLeg("", "31"), new NeutralLeg("61", "")], legs);
        Assert.Equal("45>52 >31 61>", NeutralLegList.Format(legs));
        Assert.Empty(NeutralLegList.Parse(null));
        Assert.True(NeutralLegList.Contains(legs, " 45", "52 "));
    }

    [Fact]
    public void Limit_RoundTrip_TypedText_AndDescription()
    {
        var legs = NeutralLegList.Parse("45>52@60 61>@90 31>32@x");
        Assert.Equal([new NeutralLeg("45", "52", T(0, 1)), new NeutralLeg("61", "", T(0, 1, 30)), new NeutralLeg("31", "32")], legs);
        Assert.Equal("45>52@60 61>@90 31>32", NeutralLegList.Format(legs));
        Assert.True(NeutralLegList.TryParseLimit("1:00", out var limit));
        Assert.Equal(T(0, 1), limit);
        Assert.True(NeutralLegList.TryParseLimit(" ", out limit));
        Assert.Null(limit);
        foreach (var bad in new[] { "1", "0:00", "-1:00", "1:75", "abc", "0:30.5", "10:0", "01:00:", "1:" })
            Assert.False(NeutralLegList.TryParseLimit(bad, out _), bad);

        var course = NeutralLegList.Numbered(legs, "45 52 61", new HashSet<string>());
        Assert.Equal("1→2 (45→52) до 1:00", NeutralLegList.Describe(course[0], "С", "Ф", "до {0}"));
        Assert.Equal("45→52: 1:29 − 1:00", NeutralLegList.Describe(new NeutralLegTime("45", "52", T(0, 1), T(0, 1, 29)), "С", "Ф"));
    }

    [Theory]
    [InlineData(30, 0)]
    [InlineData(59, 0)]
    [InlineData(60, 0)]
    [InlineData(89, 29)]
    public async Task ALimit_TakesOffAtMostThatMuch(int legSeconds, int countedSeconds)
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nllim"));
        await c.AddControlsAsync(1, "31", "32", "33");
        await c.AddGroupAsync("Ч21", "31 32 33", s => s.NeutralLegs = "32>33@60");
        await c.AddRunnerAsync("A", "1", "1001", "Ч21", T(10, 0));
        // Four equal legs, one of them removed with a limit of 1:00.
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 0) + TimeSpan.FromSeconds(4 * legSeconds));

        var r = await c.ResultsAsync();
        Assert.Equal(TimeSpan.FromSeconds(3 * legSeconds + countedSeconds), r["A"].ResultTime);
        Assert.Equal(TimeSpan.FromSeconds(legSeconds - countedSeconds), r["A"].Neutral.Total);
        Assert.Equal(countedSeconds > 0 ? TimeSpan.FromSeconds(legSeconds) : null, Assert.Single(r["A"].Neutral.Legs).Whole);
    }

    [Fact]
    public async Task Limits_AreEachLegsOwn_AddUpOverAMissingControl_AndTheTimeLimitGrowsByWhatWasTakenOff()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nllim2"));
        var points = await c.AddControlsAsync(1, "31", "32", "33");
        var broken = points.Single(p => p.Code == "32");
        broken.IsDisabled = true;
        await Sp.GetRequiredService<IEventStore>().UpdateControlPointAsync(c.Folder, broken);
        await c.AddGroupAsync("Two", "31 32 33", s => s.NeutralLegs = "31>32@60 32>33@1200");
        await c.AddGroupAsync("Late", "31 32 33", s => { s.NeutralLegs = "32>33@60"; s.TimeLimitSeconds = 35 * 60; });
        await c.AddRunnerAsync("Punched", "1", "1001", "Two", T(10, 0));
        await c.AddRunnerAsync("Gone", "2", "1002", "Two", T(10, 0));
        await c.AddRunnerAsync("Late", "3", "1003", "Late", T(10, 0));
        // 10 min a leg: 1:00 of the first leg and the whole second one — the second's spare time does not help the first.
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        // 32 gone and not punched: 31 → 33 is one 30-minute stretch with both limits, 21:00.
        await c.AddReadoutAsync(1, "1002", "31 33", T(10, 0), T(11, 30));
        await c.AddReadoutAsync(1, "1003", "31 32 33", T(10, 0), T(10, 40));

        var r = await c.ResultsAsync();
        Assert.Equal(T(0, 11), r["Punched"].Neutral.Total);
        Assert.Equal([new NeutralLegTime("31", "33", T(0, 21), T(0, 30))], r["Gone"].Neutral.Legs);
        Assert.Equal((FinishStatus.Ovt, T(0, 1)), (r["Late"].Status, r["Late"].Neutral.Total));   // 39:00 net > 35:00
    }

    [Fact]
    public async Task Dialog_TheLimitIsSavedAndCopied_AndABadOneBlocksSaving()
    {
        static CourseLeg L(string from, string to) => new(from, to, null, null, []);
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var vm = new NeutralLegsViewModel(Sp.GetRequiredService<ILocalizationService>(),
        [
            new NeutralLegsGroup(a, "A", true, [L("31", "32")], [new NeutralLeg("31", "32")]),
            new NeutralLegsGroup(b, "B", true, [L("31", "32")], []),
        ]);
        var leg = vm.Groups[0].Legs[0];
        leg.LimitText = "1";
        Assert.True(leg.IsLimitInvalid);
        Assert.False(vm.ConfirmCommand.CanExecute(null));
        leg.LimitText = "1:00";
        Assert.True(vm.ConfirmCommand.CanExecute(null));
        vm.CopyToOtherGroupsCommand.Execute(null);
        vm.ConfirmCommand.Execute(null);

        // Only the limit of A changed — that is a change too.
        var changed = await vm.Completion;
        Assert.Equal([new NeutralLeg("31", "32", T(0, 1))], changed![a]);
        Assert.Equal([new NeutralLeg("31", "32", T(0, 1))], changed[b]);
    }

    [Fact]
    public async Task TheSlip_SaysUnderTheLegHowMuchWasTakenOff()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nlslip"));
        await c.AddControlsAsync(1, "31", "32", "33");
        await c.AddGroupAsync("Ліміт", "31 32 33", s => s.NeutralLegs = "32>33@60");
        await c.AddGroupAsync("Весь", "31 32 33", s => s.NeutralLegs = "33>");
        await c.AddRunnerAsync("A", "1", "1001", "Ліміт", T(10, 0));
        await c.AddRunnerAsync("B", "2", "1002", "Весь", T(10, 0));
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        await c.AddReadoutAsync(1, "1002", "31 32 33", T(10, 0), T(10, 40));
        await c.SelectAsync();

        var log = await Editor.GetFinishReadoutRowsAsync();
        var limited = await Editor.GetSplitPrintDocumentAsync(log.Single(x => x.ChipNumber == "1001").Id);
        Assert.Equal(["", "", "1:00", ""], limited!.Rows.Select(x => x.NeutralText));
        Assert.Equal("10:00", limited.Rows[2].LegText);      // the chip's own time stays
        var whole = await Editor.GetSplitPrintDocumentAsync(log.Single(x => x.ChipNumber == "1002").Id);
        Assert.Equal(["", "", "", "10:00"], whole!.Rows.Select(x => x.NeutralText));
    }

    [Fact]
    public async Task SplitsHtml_ALegOverItsLimit_ShowsItsTimeAndThePartTakenOff()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nlhl"));
        await c.AddControlsAsync(1, "31", "32", "33");
        await c.AddGroupAsync("Ч21", "31 32 33", s => s.NeutralLegs = "32>33@60");
        await c.AddRunnerAsync("A", "1", "1001", "Ч21", T(10, 0));
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        var (_, html) = await SplitsHtmlAsync(c);

        Assert.Contains("<td class=\"leg-cell neutral part\" title=\"NeutralPartTip\"><span class=\"leg\">10:00</span><span class=\"off\">−1:00</span></td>", html);
        Assert.Contains("<span class=\"cum\">29:00</span>", html);
        Assert.Contains("<span class=\"cum\">39:00</span>", html);
    }

    [Fact]
    public void GroupLegs_NumbersAPlainCourse_AndUnitesVariants()
    {
        var sf = new HashSet<string>(["S1", "F1"], StringComparer.OrdinalIgnoreCase);
        var legs = NeutralLegList.GroupLegs("S1 31 32 33 F1", [], sf);
        Assert.Equal(["→31", "31→32", "32→33", "33→"], legs.Select(l => $"{l.From}→{l.To}"));
        Assert.Equal("2→3 (32→33)", NeutralLegList.Describe(legs[2], "С", "Ф"));
        Assert.Equal("С→1 (С→31)", NeutralLegList.Describe(legs[0], "С", "Ф"));

        // Two variants: a shared leg at the same place keeps its numbers, else not; each leg lists its variants.
        var variants = NeutralLegList.GroupLegs("", [("A", "31 32 33"), ("B", "31 34 32 33")], sf);
        var shared = variants.Single(l => l.From == "32" && l.To == "33");
        Assert.Equal(["A", "B"], shared.Variants);
        Assert.Null(shared.FromNumber);
        var first = variants.Single(l => l.From == "" && l.To == "31");
        Assert.Equal((0, 1), (first.FromNumber, first.ToNumber));
        Assert.Equal(["B"], variants.Single(l => l.From == "31" && l.To == "34").Variants);

        Assert.Empty(NeutralLegList.LegsOf("31 [2: 32 33 34] 35", sf));
    }

    [Fact]
    public async Task Dialog_CopiesTheTicksToGroupsWithTheLeg_AndReturnsOnlyTheChangedGroups()
    {
        static CourseLeg L(string from, string to) => new(from, to, null, null, []);
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var vm = new NeutralLegsViewModel(Sp.GetRequiredService<ILocalizationService>(),
        [
            new NeutralLegsGroup(a, "A", true, [L("", "31"), L("31", "32"), L("32", "")], []),
            new NeutralLegsGroup(b, "B", true, [L("", "31"), L("31", "32"), L("32", "33"), L("33", "")], []),
            // Removed earlier, the course no longer has it: listed ticked, so it can be cleared.
            new NeutralLegsGroup(c, "C", true, [L("", "41"), L("41", "")], [new NeutralLeg("31", "32")]),
        ]);
        Assert.Same(vm.Groups[2], vm.SelectedGroup);      // the first group with something taken out
        Assert.Equal(3, vm.Groups[2].Legs.Count);

        vm.SelectedGroup = vm.Groups[0];
        vm.Groups[0].Legs[1].IsRemoved = true;
        vm.CopyToOtherGroupsCommand.Execute(null);
        Assert.True(vm.Groups[1].Legs.Single(l => l.From == "31").IsRemoved);
        Assert.Equal(1, vm.Groups[1].RemovedCount);

        vm.ConfirmCommand.Execute(null);
        var changed = await vm.Completion;
        Assert.NotNull(changed);
        // C kept its only removed leg (A has no other leg to copy onto it): unchanged, not returned.
        Assert.Equal([a, b], changed.Keys.OrderBy(k => k == a ? 0 : 1));
        Assert.Equal([new NeutralLeg("31", "32")], changed[b]);
    }

    [Fact]
    public async Task SetCourse_TheLegsTimeIsLeftOut_PlacesFollowTheNetTime()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nl"));
        await c.AddControlsAsync(1, "S1", "31", "32", "33", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 33 F1", s => s.NeutralLegs = "32>33");
        await c.AddRunnerAsync("A", "1", "1001", "Ч21", T(10, 0));
        await c.AddRunnerAsync("B", "2", "1002", "Ч21", T(10, 0));
        await c.AddRunnerAsync("Missing", "3", "1003", "Ч21", T(10, 0));
        // A: 10 min a leg → 40:00 − 10:00. B: 36:00 in all, 9 min a leg → 27:00.
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        await c.AddReadoutAsync(1, "1002", "31 32 33", T(10, 0), T(10, 36));
        await c.AddReadoutAsync(1, "1003", "31 33", T(10, 0), T(10, 20));

        var r = await c.ResultsAsync();
        Assert.Equal((FinishStatus.Ok, T(0, 30)), (r["A"].Status, r["A"].ResultTime!.Value));
        Assert.Equal(T(0, 10), r["A"].Neutral.Total);
        Assert.Equal([new NeutralLegTime("32", "33", T(0, 10))], r["A"].Neutral.Legs);
        Assert.Equal(T(0, 27), r["B"].ResultTime);
        Assert.Equal((1, 2), (r["B"].Place!.Value, r["A"].Place!.Value));
        // The controls stay required: 32 missed is MP, and nothing is taken off.
        Assert.Equal(FinishStatus.Mp, r["Missing"].Status);
        Assert.False(r["Missing"].Neutral.Any);

        // The read-out log shows the same net time and what was taken off.
        var log = await Editor.GetFinishReadoutRowsAsync();
        var row = log.Single(x => x.ChipNumber == "1001");
        Assert.Equal(T(0, 30), row.Elapsed);
        Assert.Equal(T(0, 10), row.Neutral.Total);
    }

    [Fact]
    public async Task SetCourse_FromTheStart_AndToTheFinish()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nlsf"));
        await c.AddControlsAsync(1, "S1", "31", "32", "33", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 33 F1", s => s.NeutralLegs = ">31 33>");
        await c.AddRunnerAsync("A", "1", "1001", "Ч21", T(10, 0));
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));

        var r = await c.ResultsAsync();
        Assert.Equal(T(0, 20), r["A"].ResultTime);
        Assert.Equal(T(0, 20), r["A"].Neutral.Total);
    }

    [Fact]
    public async Task AProblematicEndWithoutAPunch_StretchesTheLegToTheNextPunch_OverlapsCountOnce()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nldis"));
        var points = await c.AddControlsAsync(1, "S1", "31", "32", "33", "F1");
        var broken = points.Single(p => p.Code == "32");
        broken.IsDisabled = true;
        await Sp.GetRequiredService<IEventStore>().UpdateControlPointAsync(c.Folder, broken);
        await c.AddGroupAsync("One", "S1 31 32 33 F1", s => s.NeutralLegs = "31>32");
        await c.AddGroupAsync("Both", "S1 31 32 33 F1", s => s.NeutralLegs = "31>32 32>33");
        await c.AddRunnerAsync("One", "1", "1001", "One", T(10, 0));
        await c.AddRunnerAsync("Both", "2", "1002", "Both", T(10, 0));
        await c.AddRunnerAsync("Punched", "3", "1003", "One", T(10, 0));
        // 31 at 10:10, 33 at 10:20, finish 10:30: 31 → (32 gone) → 33 is 10 min.
        await c.AddReadoutAsync(1, "1001", "31 33", T(10, 0), T(10, 30));
        await c.AddReadoutAsync(1, "1002", "31 33", T(10, 0), T(10, 30));
        // 32 punched after all (10 min a leg): only 31 → 32 is taken off.
        await c.AddReadoutAsync(1, "1003", "31 32 33", T(10, 0), T(10, 40));

        var r = await c.ResultsAsync();
        Assert.Equal(T(0, 20), r["One"].ResultTime);
        Assert.Equal([new NeutralLegTime("31", "33", T(0, 10))], r["One"].Neutral.Legs);
        Assert.Equal(T(0, 20), r["Both"].ResultTime);
        Assert.Equal(T(0, 30), r["Punched"].ResultTime);
    }

    [Fact]
    public async Task TheTimeLimitIsJudgedOnTheNetTime()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nlovt"));
        await c.AddControlsAsync(1, "31", "32", "33");
        await c.AddGroupAsync("Net", "31 32 33", s => { s.TimeLimitSeconds = 35 * 60; s.NeutralLegs = "32>33"; });
        await c.AddGroupAsync("Plain", "31 32 33", s => s.TimeLimitSeconds = 35 * 60);
        await c.AddRunnerAsync("Net", "1", "1001", "Net", T(10, 0));
        await c.AddRunnerAsync("Plain", "2", "1002", "Plain", T(10, 0));
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        await c.AddReadoutAsync(1, "1002", "31 32 33", T(10, 0), T(10, 40));

        var r = await c.ResultsAsync();
        Assert.Equal((FinishStatus.Ok, T(0, 30)), (r["Net"].Status, r["Net"].ResultTime!.Value));
        Assert.Equal(FinishStatus.Ovt, r["Plain"].Status);
    }

    [Fact]
    public async Task Scatter_OnlyTheVariantsThatHaveTheLeg()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nlsc"), discipline: DisciplineId.Scatter);
        await c.AddControlsAsync(1, "31", "32", "33", "34");
        await c.AddGroupAsync("Ч21", "", s => s.NeutralLegs = "32>33");
        await c.SetCourseVariantsAsync("Ч21", 1, ("A", "31 32 33"), ("B", "31 34 33"));
        await c.AddRunnerAsync("A", "1", "1001", "Ч21", T(10, 0));
        await c.AddRunnerAsync("B", "2", "1002", "Ч21", T(10, 0));
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        await c.AddReadoutAsync(1, "1002", "31 34 33", T(10, 0), T(10, 40));

        var r = await c.ResultsAsync();
        Assert.Equal(T(0, 30), r["A"].ResultTime);
        Assert.Equal(T(0, 40), r["B"].ResultTime);
    }

    [Fact]
    public void PassageRows_MarkTheVisitTheLegRunsFrom_AndTheNetTimeStandsStillOverIt()
    {
        static PassagePunch P(string code, int seconds, PassageKind kind = PassageKind.Control) =>
            new(0, code, true, null, null, TimeSpan.FromSeconds(seconds), kind);
        // 55 44 43 55 66 with 55→66 removed: only the leg into 66, from the second 55.
        IReadOnlyList<PassagePunch> passage =
        [
            P("", 0, PassageKind.Start), P("55", 60), P("44", 120), P("43", 180), P("55", 240), P("66", 330),
            P("", 400, PassageKind.Finish)
        ];
        var neutral = new NeutralDeduction(TimeSpan.FromSeconds(90), [new NeutralLegTime("55", "66", TimeSpan.FromSeconds(90))]);
        var marks = NeutralLegList.PassageRows(passage, neutral);
        Assert.Equal([false, false, false, false, false, true, false], marks.Select(m => m is not null));
        var net = NeutralLegList.NetElapsed(passage, marks);
        Assert.Equal(TimeSpan.FromSeconds(240), net[5]);
        Assert.Equal(TimeSpan.FromSeconds(310), net[6]);

        // From the start and to the finish: the start and finish rows stand for them.
        var ends = NeutralLegList.PassageRows(passage, new NeutralDeduction(TimeSpan.FromSeconds(130),
            [new NeutralLegTime("", "55", TimeSpan.FromSeconds(60)), new NeutralLegTime("66", "", TimeSpan.FromSeconds(70))]));
        Assert.Equal([false, true, false, false, false, false, true], ends.Select(m => m is not null));

        // A limit of 1:00 cut the 1:30 leg: a minute stands still, the other 30 s run on.
        var cut = NeutralLegList.PassageRows(passage, new NeutralDeduction(TimeSpan.FromSeconds(60),
            [new NeutralLegTime("55", "66", TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(90))]));
        Assert.Equal(new NeutralRow(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(30)), cut[5]);
        net = NeutralLegList.NetElapsed(passage, cut);
        Assert.Equal(TimeSpan.FromSeconds(270), net[5]);
        Assert.Equal(TimeSpan.FromSeconds(340), net[6]);
    }

    [Fact]
    public async Task SplitsHtml_TimesReadNet_TheRemovedLegIsStruckAndUnranked()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nlh"));
        await c.AddControlsAsync(1, "S1", "31", "32", "33", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 33 F1", s => s.NeutralLegs = "32>33");
        await c.AddRunnerAsync("A", "1", "1001", "Ч21", T(10, 0));
        // 10 min a leg: 31 at 10:00, 32 at 20:00, 33 at 30:00, the finish at 40:00 — 30:00 net.
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        var (doc, html) = await SplitsHtmlAsync(c);

        var group = Assert.Single(doc.Groups);
        Assert.Equal("NeutralLegsLabel: 2→3 (32→33)", group.NeutralLegsText);
        Assert.Contains("NeutralLegsLabel: 2→3 (32→33)", html);
        var row = Assert.Single(group.Rows);
        Assert.Equal("0:30:00", row.ResultText);
        Assert.StartsWith("−", row.NeutralText);
        Assert.Contains("10:00", row.NeutralText);
        Assert.Contains("<span class=\"result-detail neutral\"", html);

        // The column of 33 is hatched; its leg is struck through with no place; the time from the start stands still at 33
        // (20:00 twice) and the finish reads the result.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<th class=\"col-cp neutral\""));
        Assert.Contains("<td class=\"leg-cell neutral\" title=\"NeutralLegTip\"><span class=\"leg\">10:00</span></td>", html);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "<span class=\"cum\">20:00</span>").Count);
        Assert.Contains("<span class=\"cum\">30:00</span>", html);
        Assert.DoesNotContain("<span class=\"cum\">40:00</span>", html);
    }

    [Fact]
    public async Task SplitsHtml_Scatter_StrikesTheLegOnlyWhereTheVariantHasIt()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nlhs"), discipline: DisciplineId.Scatter);
        await c.AddControlsAsync(1, "31", "32", "33", "34");
        await c.AddGroupAsync("Ч21", "", s => s.NeutralLegs = "32>33");
        await c.SetCourseVariantsAsync("Ч21", 1, ("A", "31 32 33"), ("B", "31 34 33"));
        await c.AddRunnerAsync("A", "1", "1001", "Ч21", T(10, 0));
        await c.AddRunnerAsync("B", "2", "1002", "Ч21", T(10, 0));
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        await c.AddReadoutAsync(1, "1002", "31 34 33", T(10, 0), T(10, 40));
        var (doc, html) = await SplitsHtmlAsync(c);

        var group = Assert.Single(doc.Groups);
        Assert.Equal(SplitsLayout.Scored, group.Layout);
        var a = group.Rows.Single(r => r.FullName == "A");
        var b = group.Rows.Single(r => r.FullName == "B");
        Assert.Contains(a.NeutralRows, r => r is not null);
        Assert.Empty(b.NeutralRows);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "leg-cell scoring neutral"));
        // A: 10:00, 20:00, 20:00 at 33 (it stands still), 30:00 at the finish; B: 10:00, 20:00, 30:00, 40:00 as punched.
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "<span class=\"cum\">20:00</span>").Count);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<span class=\"cum\">40:00</span>"));
    }

    private static async Task<(SplitExportDocument Doc, string Html)> SplitsHtmlAsync(CompetitionBuilder c)
    {
        await c.SelectAsync();
        var data = await Editor.GetDaySplitsExportDataAsync(c.Day(1).Id);
        var doc = Sp.GetRequiredService<ISplitExportBuilder>().Build(data, Labels.Make<SplitExportHeader>(), Labels.Make<SplitExportLabels>());
        return (doc, System.Text.Encoding.UTF8.GetString(Sp.GetRequiredService<ISplitHtmlWriter>().Write(doc)));
    }

    [Fact]
    public async Task Relay_EachLegLeavesItOut_AndTheTeamTimeIsTheirSum()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nlrel"), discipline: DisciplineId.Relay);
        await c.AddControlsAsync(1, "31", "32", "33");
        await c.AddGroupAsync("R", "31 32 33", s => s.NeutralLegs = "32>33");
        await c.SetRelaySettingsAsync("R", 1, 2, T(10, 0));
        await c.AddRunnerAsync("L1", "", "7101", "R");
        await c.AddRunnerAsync("L2", "", "7102", "R");
        await c.AddRelayTeamAsync("R", 71, "71", 1, ("L1", 1), ("L2", 2));
        // No chip start: the builder spaces the punches from 30 min before the finish — 7:30 a leg.
        await c.AddReadoutAsync(1, "7101", "31 32 33", null, T(10, 40));
        await c.AddReadoutAsync(1, "7102", "31 32 33", null, T(11, 20));

        var r = await c.ResultsAsync();
        Assert.Equal(T(0, 32, 30), r["L1"].ResultTime);
        Assert.Equal(T(0, 32, 30), r["L2"].ResultTime);   // leg 2 still starts at leg 1's real finish, 10:40
        var team = r["L1"].Team!;
        Assert.Equal(FinishStatus.Ok, team.Status);
        Assert.Equal(T(1, 5), team.Time);
    }

    [Fact]
    public async Task EditorRoundTrip_TheGroupsRowSaveKeepsThem_TheProtocolPrintsThem_AndTheCheckWarns()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("nled"));
        await c.AddControlsAsync(1, "S1", "31", "32", "33", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 33 F1");
        await c.AddGroupAsync("Ж21", "S1 31 33 F1");
        await c.AddRunnerAsync("A", "1", "1001", "Ч21", T(10, 0));
        await c.AddRunnerAsync("B", "2", "1002", "Ж21", T(10, 0));
        await c.SelectAsync();

        var groups = await Editor.GetNeutralLegsAsync();
        var men = groups.Single(g => g.Name == "Ч21");
        Assert.True(men.HasLegs);
        Assert.Equal(4, men.Legs.Count);
        Assert.Empty(men.Removed);

        var changed = await Editor.SetNeutralLegsAsync(new Dictionary<Guid, IReadOnlyList<NeutralLeg>>
        {
            [men.GroupId] = [new NeutralLeg("32", "33")],
            [groups.Single(g => g.Name == "Ж21").GroupId] = [new NeutralLeg("32", "33")],
        });
        Assert.Equal(2, changed);

        // A «Групи» row edit (a fresh GroupDaySettings) leaves them alone.
        var row = (await Editor.GetGroupDayRowsAsync()).Single(g => g.Name == "Ч21");
        Assert.Equal("32>33", row.NeutralLegs);
        await Editor.UpdateGroupDayRowAsync(row with { DistanceKm = 4.2m });
        Assert.Equal("32>33", (await c.GetGroupSettingsAsync("Ч21", 1)).NeutralLegs);

        var protocol = await c.ProtocolDataAsync();
        var leg = Assert.Single(protocol.Groups.Single(g => g.Name == "Ч21").NeutralLegs);
        Assert.Equal((2, 3), (leg.FromNumber, leg.ToNumber));

        // «Ж21» has no 32 → 33: the day check warns.
        var readiness = await Editor.GetDayReadinessAsync(c.Day(1).Id);
        var issue = Assert.Single(readiness.Issues, i => i.Kind == ReadinessKind.NeutralLegNotOnCourse);
        Assert.Equal(["Ж21", "32→33"], issue.Args);
        Assert.Equal(ReadinessSeverity.Warning, issue.Severity);
    }
}
