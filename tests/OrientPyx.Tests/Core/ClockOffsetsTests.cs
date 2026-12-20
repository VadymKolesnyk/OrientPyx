using System.Text;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «Поправка часу станцій» (<c>EventDay.ClockOffsetsJson</c>): the offsets are added to the stations' times wherever a
/// read-out is judged; the stored read-outs stay raw. A finish offset moves the result, a КП offset the splits.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ClockOffsetsTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();

    private static TimeSpan T(int h, int m, int s = 0) => new(h, m, s);

    [Fact]
    public void ParseText_AcceptsTheTypedForms_AndRejectsTheRest()
    {
        Assert.True(ClockOffsets.TryParseText("+1:00:00", out var o));
        Assert.Equal(T(1, 0), o);
        Assert.True(ClockOffsets.TryParseText(" -0:00:30 ", out o));
        Assert.Equal(T(0, 0, -30), o);
        Assert.True(ClockOffsets.TryParseText("-00:00:00,5", out o));
        Assert.Equal(TimeSpan.FromMilliseconds(-500), o);
        Assert.True(ClockOffsets.TryParseText("2:15", out o));
        Assert.Equal(T(0, 2, 15), o);
        Assert.True(ClockOffsets.TryParseText("", out o));
        Assert.Equal(TimeSpan.Zero, o);
        Assert.True(ClockOffsets.TryParseText("0:00:00.1234567", out o));
        Assert.Equal(1234567, o.Ticks);   // full precision, never rounded
        foreach (var bad in new[] { "abc", "1:70:00", "1:2:3:4", "+", "1::2", "0:00:61" })
            Assert.False(ClockOffsets.TryParseText(bad, out _), bad);

        Assert.Equal("+1:00:00", ClockOffsets.FormatText(T(1, 0)));
        Assert.Equal("-0:00:30", ClockOffsets.FormatText(T(0, 0, -30)));
        Assert.Equal("+0:00:00.5", ClockOffsets.FormatText(TimeSpan.FromMilliseconds(500)));
        Assert.Equal("", ClockOffsets.FormatText(TimeSpan.Zero));
    }

    [Fact]
    public void Serialize_Parse_RoundTrip_ZeroHasNoEntry()
    {
        var offsets = new ClockOffsets(T(1, 0), T(0, 0, -30),
            new Dictionary<string, TimeSpan> { ["45"] = T(1, 0), ["46"] = TimeSpan.Zero, ["31"] = TimeSpan.FromTicks(1234567) });
        var json = offsets.Serialize();
        Assert.Contains("\"start\":\"01:00:00\"", json);
        Assert.Contains("\"finish\":\"-00:00:30\"", json);
        Assert.DoesNotContain("46", json);

        var back = ClockOffsets.Parse(json);
        Assert.Equal(T(1, 0), back.Start);
        Assert.Equal(T(0, 0, -30), back.Finish);
        Assert.Equal(T(1, 0), back.For(" 45 "));
        Assert.Equal(1234567, back.For("31").Ticks);
        Assert.Equal(TimeSpan.Zero, back.For("99"));

        Assert.True(ClockOffsets.Parse(null).IsEmpty);
        Assert.True(ClockOffsets.Parse("not json").IsEmpty);
        Assert.Equal("", ClockOffsets.Empty.Serialize());
    }

    [Fact]
    public void Apply_ShiftsStartFinishAndEveryPunchOfAControl_KeepsOrderAndContentKey()
    {
        var t0 = new DateTimeOffset(2026, 9, 6, 10, 0, 0, TimeSpan.Zero);
        var codes = new[] { ("31", 10), ("45", 20), ("31", 30), ("46", 40) };
        var readout = new FinishReadout
        {
            ChipNumber = "1", StartTime = t0, FinishTime = t0.AddMinutes(50), Punches = "31 45 31 46",
            PunchTimes = string.Join(',', codes.Select(c => $"{c.Item1}@{t0.AddMinutes(c.Item2).UtcTicks}")),
            ContentKey = "key"
        };
        var offsets = new ClockOffsets(T(0, 1), T(0, 5),
            new Dictionary<string, TimeSpan> { ["45"] = T(1, 0), ["31"] = T(0, 0, -10) });

        var shifted = offsets.Apply(readout);
        Assert.NotSame(readout, shifted);
        Assert.Equal(t0.AddMinutes(1), shifted.StartTime);
        Assert.Equal(t0.AddMinutes(55), shifted.FinishTime);
        Assert.Equal("31 45 31 46", shifted.Punches);
        Assert.Equal("key", shifted.ContentKey);
        var punches = shifted.PunchTimes.Split(',').Select(s => (Code: s[..s.IndexOf('@')], Ticks: long.Parse(s[(s.IndexOf('@') + 1)..]))).ToList();
        Assert.Equal(["31", "45", "31", "46"], punches.Select(p => p.Code));
        Assert.Equal(
            new[] { t0.AddMinutes(10).AddSeconds(-10), t0.AddMinutes(80), t0.AddMinutes(30).AddSeconds(-10), t0.AddMinutes(40) }.Select(t => t.UtcTicks),
            punches.Select(p => p.Ticks));
        // The original is untouched.
        Assert.Equal(t0, readout.StartTime);

        Assert.Same(readout, ClockOffsets.Empty.Apply(readout));
        Assert.Equal(["31", "45"], offsets.EntriesFor(readout).Where(e => e.Kind == ClockOffsetKind.Control).Select(e => e.Code));
    }

    private static async Task<CompetitionBuilder> SetUpAsync(string tag)
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next(tag));
        await c.AddControlsAsync(1, "31", "32", "33");
        await c.AddGroupAsync("Ч21", "31 32 33");
        await c.AddRunnerAsync("A", "1", "1001", "Ч21", T(10, 0));
        await c.SelectAsync();
        return c;
    }

    [Fact]
    public async Task AFinishOffsetShiftsTheResult_EveryOutputFollows_TheStoredReadoutStaysRaw()
    {
        var c = await SetUpAsync("co-finish");
        var readout = await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        Assert.Equal(T(0, 40), (await c.ResultsAsync())["A"].ResultTime);

        await Editor.SetClockOffsetsAsync(c.Day(1).Id, new ClockOffsets(TimeSpan.Zero, T(0, 5), new Dictionary<string, TimeSpan>()));

        // Results, the protocol, the finish log, the slip, the splits.
        var results = await c.ResultsAsync();
        Assert.Equal(T(0, 45), results["A"].ResultTime);
        Assert.Equal(FinishStatus.Ok, results["A"].Status);
        var protocol = await c.ProtocolDataAsync();
        Assert.Equal(T(0, 45), protocol.Groups.Single().Rows.Single().Result.ResultTime);

        var log = await Editor.GetFinishReadoutRowsAsync();
        var row = log.Single();
        Assert.Equal(T(0, 45), row.Elapsed);
        Assert.Equal(readout.FinishTime!.Value.AddMinutes(5), row.FinishTime);
        Assert.Equal([ClockOffsetKind.Finish], row.ClockOffsets.Select(e => e.Kind));

        var slip = await Editor.GetSplitPrintDocumentAsync(readout.Id);
        Assert.Contains("45:00", slip!.ResultText);
        var splits = await Editor.GetFinishSplitsAsync(readout.Id);
        Assert.Equal(T(0, 45), splits!.Passage.Last().Elapsed);

        // IOF and MOP take the same shifted times.
        var iof = Encoding.UTF8.GetString(await Sp.GetRequiredService<IIofExportService>()
            .BuildAsync(new IofExportRequest(IofListKind.ResultList, [c.Day(1).Id], "День")));
        Assert.Contains(">2700<", iof);
        Assert.DoesNotContain(">2400<", iof);
        var mop = await Editor.GetMopExportDataAsync(c.Day(1).Id, false);
        Assert.Equal(T(0, 45), mop.Runners.Single().RunningTime);

        // The stored read-out never changed; removing the offset brings the old result back at once.
        var stored = (await Store.GetFinishReadoutsAsync(c.Folder, c.Day(1).Id)).Single();
        Assert.Equal(readout.FinishTime, stored.FinishTime);
        Assert.Equal(readout.PunchTimes, stored.PunchTimes);
        await Editor.SetClockOffsetsAsync(c.Day(1).Id, ClockOffsets.Empty);
        Assert.Equal(T(0, 40), (await c.ResultsAsync())["A"].ResultTime);
    }

    [Fact]
    public async Task AStartOffsetShiftsTheResult_AControlOffsetShiftsTheSplits_AndNeverTheStatus()
    {
        var c = await SetUpAsync("co-ctrl");
        var readout = await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        var day = c.Day(1).Id;

        // 32's station runs an hour fast: its punch is at 11:20 instead of 10:20 — the splits show it, the course is still
        // taken in order (the judging goes by the chip's sequence), the result is the finish − start.
        await Editor.SetClockOffsetsAsync(day, new ClockOffsets(TimeSpan.Zero, TimeSpan.Zero,
            new Dictionary<string, TimeSpan> { ["32"] = T(1, 0) }));
        var results = await c.ResultsAsync();
        Assert.Equal(FinishStatus.Ok, results["A"].Status);
        Assert.Equal(T(0, 40), results["A"].ResultTime);
        var passage = (await Editor.GetFinishSplitsAsync(readout.Id))!.Passage.Where(p => p.Code == "32").Single();
        Assert.Equal(T(1, 20), passage.Elapsed);
        Assert.Equal(T(1, 10), passage.Leg);   // leg 31 -> 32 = 10 min + the hour

        // The start's offset moves the result too.
        await Editor.SetClockOffsetsAsync(day, new ClockOffsets(T(0, 0, -30), TimeSpan.Zero, new Dictionary<string, TimeSpan>()));
        Assert.Equal(T(0, 40, 30), (await c.ResultsAsync())["A"].ResultTime);
    }

    [Fact]
    public async Task AMissingControlStaysMp_WhateverTheOffsets()
    {
        var c = await SetUpAsync("co-mp");
        await c.AddRunnerAsync("B", "2", "1002", "Ч21", T(10, 0));
        await c.AddReadoutAsync(1, "1002", "31 33", T(10, 0), T(10, 30));
        Assert.Equal(FinishStatus.Mp, (await c.ResultsAsync())["B"].Status);
        await Editor.SetClockOffsetsAsync(c.Day(1).Id, new ClockOffsets(T(0, 3), T(1, 0),
            new Dictionary<string, TimeSpan> { ["31"] = T(0, 10), ["33"] = T(-2, 0) }));
        Assert.Equal(FinishStatus.Mp, (await c.ResultsAsync())["B"].Status);
    }

    [Fact]
    public async Task TheEditModalShowsTheRawTimes_AndSavingItDoesNotApplyTheOffsetTwice()
    {
        var c = await SetUpAsync("co-edit");
        var readout = await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        await Editor.SetClockOffsetsAsync(c.Day(1).Id, new ClockOffsets(TimeSpan.Zero, T(0, 5), new Dictionary<string, TimeSpan>()));

        var data = (await Editor.GetFinishReadoutEditAsync(readout.Id))!;
        Assert.Equal(readout.FinishTime, data.FinishTime);            // the station's own time
        Assert.Equal([ClockOffsetKind.Finish], data.ClockOffsets.Select(e => e.Kind));

        await Editor.UpdateFinishReadoutAsync(new FinishReadoutEdit
        {
            Id = data.Id, ChipNumber = data.ChipNumber, StartTime = data.StartTime, FinishTime = data.FinishTime,
            Punches = data.Punches, ManualStatus = null
        });
        var stored = (await Store.GetFinishReadoutsAsync(c.Folder, c.Day(1).Id)).Single();
        Assert.Equal(readout.FinishTime, stored.FinishTime);
        Assert.Equal(T(0, 45), (await c.ResultsAsync())["A"].ResultTime);
    }

    [Fact]
    public async Task RenamingAControl_CarriesItsOffset_DeletingLeavesIt_AClosedDayRefuses_ReadinessListsIt()
    {
        var c = await SetUpAsync("co-rename");
        var day = c.Day(1).Id;
        await Editor.SetClockOffsetsAsync(day, new ClockOffsets(T(0, 1), TimeSpan.Zero,
            new Dictionary<string, TimeSpan> { ["32"] = T(1, 0) }));

        var point = (await Editor.GetControlPointsAsync()).Single(p => p.Code == "32");
        point.Code = "52";
        await Editor.UpdateControlPointAsync(point);
        var offsets = await Editor.GetClockOffsetsAsync(day);
        Assert.Equal(T(1, 0), offsets.For("52"));
        Assert.Equal(TimeSpan.Zero, offsets.For("32"));
        Assert.Equal(T(0, 1), offsets.Start);

        var readiness = await Editor.GetDayReadinessAsync(day);
        var issue = Assert.Single(readiness.Issues, i => i.Kind == ReadinessKind.ClockOffsetsActive);
        Assert.Equal(["+0:01:00", "—", "52 +1:00:00"], issue.Args);
        Assert.Equal(ReadinessSeverity.Info, issue.Severity);

        var closed = c.Day(1);
        closed.IsLocked = true;
        await Store.UpdateDayAsync(c.Folder, closed);
        await Assert.ThrowsAsync<DayLockedException>(() => Editor.SetClockOffsetsAsync(day, ClockOffsets.Empty));
        // A closed day still reads with its offsets.
        Assert.Equal(T(1, 0), (await Editor.GetClockOffsetsAsync(day)).For("52"));
    }

    [Fact]
    public async Task OnlyOffsets_IsAReminder_NotAProblem()
    {
        var c = await SetUpAsync("co-reminder");
        await Editor.SetClockOffsetsAsync(c.Day(1).Id, new ClockOffsets(T(0, 1), TimeSpan.Zero, new Dictionary<string, TimeSpan>()));

        var readiness = await Editor.GetDayReadinessAsync(c.Day(1).Id);
        Assert.Equal(0, readiness.Errors);
        Assert.Equal(0, readiness.Warnings);
        Assert.Equal(1, readiness.Infos);
        Assert.Equal(ReadinessSeverity.Info, Assert.Single(readiness.Issues).Severity);

        // The dashboard counts no problem: «Усе готово» + one reminder.
        var dashboard = await Editor.GetDashboardAsync();
        Assert.Equal(0, dashboard.ReadinessErrors);
        Assert.Equal(0, dashboard.ReadinessWarnings);
        Assert.Equal(1, dashboard.ReadinessInfos);
    }

    [Fact]
    public async Task NoOffsets_TheResultsAreTheSameAsBefore_AndTheDaysRowSaveKeepsTheOffsets()
    {
        var c = await SetUpAsync("co-none");
        await c.AddReadoutAsync(1, "1001", "31 32 33", T(10, 0), T(10, 40));
        var before = await c.SnapshotAsync();
        await Editor.SetClockOffsetsAsync(c.Day(1).Id, new ClockOffsets(TimeSpan.Zero, T(0, 5), new Dictionary<string, TimeSpan>()));
        await Editor.SetClockOffsetsAsync(c.Day(1).Id, ClockOffsets.Empty);
        Assert.Equal(before, await c.SnapshotAsync());

        await Editor.SetClockOffsetsAsync(c.Day(1).Id, new ClockOffsets(TimeSpan.Zero, T(0, 5), new Dictionary<string, TimeSpan>()));
        var day = c.Day(1);
        day.Venue = "Парк";
        day.ClockOffsetsJson = string.Empty;           // a day row built anew (the «Дні» page) knows nothing of it
        await Store.UpdateDayAsync(c.Folder, day);
        Assert.Equal(T(0, 5), (await Editor.GetClockOffsetsAsync(c.Day(1).Id)).Finish);
    }
}
