using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.AutoBackup;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// What a secretary runs into on a race day: a chip typed with spaces, a group named a little differently in the file, a
/// finish before the start, swapped relay chips, a second draw with runners already in, a wrong number in «Швидке зняття».
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SecretaryFlowTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    private static TimeSpan T(int h, int m) => new(h, m, 0);

    // ── Import and typing

    [Theory]
    [InlineData("90 01 234", "9001234")]
    [InlineData(" 9001234\xA0", "9001234")]
    [InlineData("9001234", "9001234")]
    [InlineData(null, "")]
    public void ChipText_HasNoSpaces(string? typed, string stored) => Assert.Equal(stored, ChipText.Clean(typed));

    [Fact]
    public void GroupName_IsFoundWithoutLookingAtSpaces_AnExactNameFirst()
    {
        Assert.True(GroupNameMatch.Same("Ч 21", "Ч21"));
        Assert.False(GroupNameMatch.Same("Ч21", "Ч21Е"));
        Assert.Equal("Ч 21", GroupNameMatch.Find(["Ч21", "Ч 21"], "Ч 21", g => g));
        Assert.Equal("Ч21", GroupNameMatch.Find(["Ч21", "Ж21"], "Ч 21", g => g));
        Assert.Null(GroupNameMatch.Find(["Ч21"], " ", g => g));
    }

    [Theory]
    [InlineData("M21", "Ч21")]
    [InlineData("W 18", "Ж18")]
    [InlineData("M35", null)]
    [InlineData("OPEN", null)]
    public void GroupName_SuggestsTheSameClassInAnotherLanguage(string imported, string? suggested) =>
        Assert.Equal(suggested, GroupNameMatch.Suggest(imported, ["Ж18", "Ч21"]));

    [Fact]
    public void AthleteWithoutACode_IsRecognisedByNameAndYear_TwoCodesAreTwoPeople()
    {
        static DateTimeOffset Born(int year) => new(year, 3, 4, 0, 0, 0, TimeSpan.Zero);
        var known = new Participant { FullName = "Коваль Іван", BirthDate = Born(1990), FsouCode = "12345" };
        var clubs = new Dictionary<Guid, string>();

        UofParticipant Row(int year, string code = "") => new() { FullName = "Коваль Іван", BirthDate = Born(year), FsouCode = code };

        Assert.Same(known, ImportPersonMatch.ByNameAndYear([Row(1990)], [known], clubs)[0]);
        Assert.Empty(ImportPersonMatch.ByNameAndYear([Row(1991)], [known], clubs));
        Assert.Empty(ImportPersonMatch.ByNameAndYear([Row(1990, "99999")], [known], clubs));
        // One person is taken by one row.
        Assert.Single(ImportPersonMatch.ByNameAndYear([Row(1990), Row(1990)], [known], clubs));
    }

    // ── Finish

    [Fact]
    public async Task FinishBeforeStart_HasNoPlace_AndSaysWhy()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("sec-before"));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч21", "31");
        await c.AddRunnerAsync("Good", "1", "8200001", "Ч21", T(10, 0));
        await c.AddRunnerAsync("Wrong", "2", "8200002", "Ч21", T(10, 40));
        await c.AddReadoutAsync(1, "8200001", "31", null, T(10, 30));
        await c.AddReadoutAsync(1, "8200002", "31", null, T(10, 35));
        await c.SelectAsync();

        var results = await c.ResultsAsync();
        Assert.Equal(1, results["Good"].Place);
        Assert.Null(results["Wrong"].Place);
        Assert.True(results["Wrong"].FinishBeforeStart);
        // The judge decides on the status: the program does not make one up.
        Assert.Equal(FinishStatus.Ok, results["Wrong"].Status);
        var log = await Editor.GetFinishReadoutLogAsync();
        Assert.Equal(["8200002"], log.Rows.Where(r => r.FinishBeforeStart).Select(r => r.ChipNumber));
    }

    [Fact]
    public async Task RelayChipsSwappedBetweenLegs_AreNoticed_AndTheSwapFixesBothLegs()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("sec-swap"), discipline: DisciplineId.Relay);
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч21", "31");
        await c.SetRelaySettingsAsync("Ч21", 1, legCount: 2, massStart: T(10, 0));
        // Each took the other's chip: the first leg's runner holds the chip that finished last.
        await c.AddRunnerAsync("First", "1", "8300002", "Ч21");
        await c.AddRunnerAsync("Second", "2", "8300001", "Ч21");
        await c.AddRelayTeamAsync("Ч21", 1, "Команда", 1, ("First", 1), ("Second", 2));
        await c.AddReadoutAsync(1, "8300001", "31", null, T(10, 30));
        await c.AddReadoutAsync(1, "8300002", "31", null, T(11, 5));
        await c.SelectAsync();

        var row = Assert.Single((await Editor.GetFinishReadoutLogAsync()).Rows, r => r.ChipSwap is not null);
        var swap = row.ChipSwap!;
        Assert.Equal((2, "Second", "First"), (swap.Leg, swap.FullName, swap.PreviousFullName));

        await Editor.SwapParticipantDayChipsAsync(swap.ParticipantId, swap.DayId, swap.PreviousChip, swap.Chip);

        var fixedLog = await Editor.GetFinishReadoutLogAsync();
        Assert.DoesNotContain(fixedLog.Rows, r => r.ChipSwap is not null || r.FinishBeforeStart);
        Assert.Equal("8300001", (await c.GetLinkAsync("First", 1)).Chip);
        Assert.Equal("8300002", (await c.GetLinkAsync("Second", 1)).Chip);
    }

    [Fact]
    public async Task EditWindow_ListsTheUnfinishedFirst_AndNamesTheGroupsThePunchesFit()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("sec-edit"));
        await c.AddControlsAsync(1, "31", "32", "33");
        await c.AddGroupAsync("Ч21", "31 32 33");
        await c.AddGroupAsync("Ж21", "33 32");
        await c.AddRunnerAsync("Аня", "1", "8400001", "Ж21", T(10, 0));
        await c.AddRunnerAsync("Яків", "2", "8400002", "Ч21", T(10, 1));
        await c.AddReadoutAsync(1, "8400001", "33 32", null, T(10, 30));
        var unknown = await c.AddReadoutAsync(1, "8400999", "31 32 33", null, T(10, 40));
        await c.SelectAsync();

        var data = await Editor.GetFinishReadoutEditAsync(unknown.Id);

        Assert.NotNull(data);
        Assert.Equal(["Яків", "Аня"], data.Participants.Select(p => p.FullName));
        Assert.Equal([false, true], data.Participants.Select(p => p.HasFinished));
        Assert.Equal(["Ч21"], data.MatchingGroups);
    }

    // ── A second draw, withdrawals

    [Fact]
    public async Task SecondDraw_TakesOnlyThoseWithoutAStart_AfterTheLastOne()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("sec-draw"));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч21", "31");
        await c.AddRunnerAsync("A", "1", "8450001", "Ч21", T(11, 0));
        await c.AddRunnerAsync("B", "2", "8450002", "Ч21", T(11, 4));
        await c.AddRunnerAsync("Late", "3", "8450003", "Ч21");
        await c.SelectAsync();
        var data = await Editor.GetDrawPrepDataAsync(c.Day(1).Id);
        var group = Assert.Single(data.Groups);

        var rerun = new DrawRerun(data);

        Assert.Equal(["Late"], rerun.Only(group).Members.Select(m => m.FullName));
        // The grid is 11:00 + N × 2 min: the first slot after 11:04.
        Assert.Equal(T(11, 6), rerun.FirstFree([group], T(11, 0), TimeSpan.FromMinutes(2)));
        Assert.Equal(T(12, 0), rerun.FirstFree([group], T(12, 0), TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public void QuickWithdrawal_IsNotSavedWithANumberNobodyHas()
    {
        var member = new QuickWithdrawalMember(Guid.NewGuid(), "7", "Коваль", false, null);
        var vm = new QuickWithdrawalViewModel(Sp.GetRequiredService<ILocalizationService>(), new QuickWithdrawalData([member]),
            layoutStore: null!);
        var row = vm.Rows[0];
        row.Number = "99";
        row.SelectedStatus = row.Statuses.Single(s => s.Status == FinishStatus.Dns);

        Assert.True(row.IsUnknownNumber);
        Assert.Contains("99", row.FullName);
        vm.ConfirmCommand.Execute(null);
        Assert.False(vm.Completion.IsCompleted);

        row.Number = "7";
        Assert.False(row.IsUnknownNumber);
        vm.ConfirmCommand.Execute(null);
        Assert.True(vm.Completion.IsCompleted);
    }

    // ── Readiness and the preparation steps

    [Fact]
    public async Task Rogaine_WithoutPointsTimeLimitAndTeam_IsWarnedAbout()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("sec-rogaine"), discipline: DisciplineId.Rogaine);
        await c.AddControlsAsync(1, "31", "32");
        await c.AddGroupAsync("ЧЧ", "31 32");
        await c.AddRunnerAsync("Сам", "1", "8500001", "ЧЧ", T(10, 0));
        await c.SelectAsync();

        var issues = (await Editor.GetDayReadinessAsync(c.Day(1).Id)).Issues;

        foreach (var kind in new[]
                 { ReadinessKind.ControlPointsWithoutPoints, ReadinessKind.GroupWithoutTimeLimit, ReadinessKind.RunnerWithoutTeam })
            Assert.Equal(ReadinessSeverity.Warning, Assert.Single(issues, i => i.Kind == kind).Severity);
    }

    [Fact]
    public async Task Dashboard_TicksThePreparationStepsAsTheDataComes()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("sec-steps"));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч21", "31");
        await c.AddRunnerAsync("A", "1", "", "Ч21");
        await c.SelectAsync();

        var steps = (await Editor.GetDashboardAsync()).Preparation;
        Assert.Equal(
            [PreparationStepKind.ControlPoints, PreparationStepKind.Groups, PreparationStepKind.Participants, PreparationStepKind.Chips, PreparationStepKind.Starts],
            steps.Select(s => s.Kind));
        Assert.Equal([true, true, true, false, false], steps.Select(s => s.Done));

        await c.UpdateLinkAsync("A", 1, l => { l.Chip = "8600001"; l.StartTime = T(10, 0); });
        Assert.All((await Editor.GetDashboardAsync()).Preparation, s => Assert.True(s.Done));
    }

    // ── The copy before clearing the read-outs

    [Fact]
    public async Task BeforeClear_ACopyIsMadeWithTheCopiesSwitchedOff_AndKeepsItsMark()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("sec-clear"));
        await c.SelectAsync();
        var settingsService = Sp.GetRequiredService<IAppSettingsService>();
        var before = await settingsService.GetAutoBackupSettingsAsync();
        var folder = Path.Combine(TestEnvironment.Instance.DataRoot, "auto-backup", $"clear-{Guid.NewGuid():N}");
        try
        {
            await settingsService.SaveAutoBackupSettingsAsync(new AutoBackupSettings { Folder = folder });
            var service = new AutoBackupService(
                settingsService, Sp.GetRequiredService<AutoBackupEngine>(), Sp.GetRequiredService<IEventStore>(),
                Sp.GetRequiredService<ISessionService>(), Sp.GetRequiredService<IDataChangeBus>(), Sp.GetRequiredService<IWorkspaceMode>(),
                Sp.GetRequiredService<ILocalizationService>(), new BackgroundActivityService(), Sp.GetRequiredService<IActivityLog>());

            var outcome = await service.BackupBeforeClearAsync();

            Assert.True(File.Exists(outcome?.Path));
            var copy = Assert.Single(Sp.GetRequiredService<IBackupFolder>().List(folder, c.Summary.Identifier));
            Assert.Equal(BackupKind.BeforeClear, copy.Kind);
        }
        finally
        {
            await settingsService.SaveAutoBackupSettingsAsync(before);
        }
    }
}
