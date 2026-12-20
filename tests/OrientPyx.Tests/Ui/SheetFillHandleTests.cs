using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// The fill handle on the day grid, driven by real pointer input: the dot sits on the selected cell's corner; dragging
/// it down copies a number into the cells it passes, with Ctrl it continues the series, and the filled block ends up
/// selected; a double click fills down to the last row.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SheetFillHandleTests
{
    private readonly HeadlessApp _app;
    private readonly ITestOutputHelper _output;

    public SheetFillHandleTests(HeadlessApp app, ITestOutputHelper output)
    {
        _app = app;
        _output = output;
    }

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Fact]
    public async Task DraggingTheHandleCopiesAndCtrlContinuesTheSeries()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_fill"));
        await c.AddGroupAsync("Ч21", "31");
        for (var i = 1; i <= 8; i++)
            await c.AddRunnerAsync($"Бігун {i:00}", i.ToString(), "", "Ч21");
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var participants = Assert.IsType<ParticipantsViewModel>(Shell().SelectedPage);
        if (participants.IsRosterMode)
        {
            await _app.OnUiAsync(() => participants.SelectedDay = participants.DayOptions.First(d => !d.IsRoster));
            await _app.SettleAsync();
        }
        await _app.WaitUntilAsync(() => participants.IsDayMode && participants.Participants.Count == 8, what: "8 day rows");

        var table = await _app.OnUiAsync(() =>
            _app.Window.GetVisualDescendants().OfType<SheetTable>().Single(t => t.Name == "DayTable"));
        await _app.WaitUntilAsync(() => table.VisibleItems.Count == 8, what: "day table shows the rows");
        await _app.SettleAsync();

        var paymentPath = await _app.OnUiAsync(() => PaymentPastePath(table));
        string Payment(int row) => (string?)ReadPath(table.VisibleItems[row]!, paymentPath) ?? string.Empty;
        await _app.OnUiAsync(() =>
        {
            WritePath(table.VisibleItems[0]!, paymentPath, "150");
            WritePath(table.VisibleItems[4]!, paymentPath, "10");
        });
        // Let those two saves land first: their refresh rebuilds the view, which drops a drag in progress (by design —
        // the rows' indices may have moved), and a drag started under it would write nothing.
        await _app.OnUiAsync(() => participants.FlushPendingWritesAsync());
        await _app.SettleAsync();

        // «Оплата» sits right of the window's edge: scroll the body so its cells are on screen (a click there misses).
        await ScrollToColumnAsync(table, "payment");

        var window = _app.Window;

        // Select the «Оплата» cell of row 0: the dot appears on its bottom-right corner.
        var row0 = await _app.OnUiAsync(() => CellCenter(table, 0, "payment"));
        await _app.OnUiAsync(() => window.MouseDown(row0, MouseButton.Left));
        await _app.OnUiAsync(() => window.MouseUp(row0, MouseButton.Left));
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => Handle(table).IsVisible, what: "the fill handle shows");
        await _app.ScreenshotAsync("fill-05-handle");
        var (handle, corner) = await _app.OnUiAsync(() => (HandleCenter(table), CellCorner(table, 0, "payment")));
        _output.WriteLine($"handle {handle}, cell corner {corner}");
        Assert.True(Math.Abs(handle.X - corner.X) < 1.5 && Math.Abs(handle.Y - corner.Y) < 1.5, "the dot is not on the cell's corner");

        // Drag it down onto row 2: rows 1 and 2 get a copy, row 3 is untouched.
        var row2 = await _app.OnUiAsync(() => CellCenter(table, 2, "payment"));
        await _app.OnUiAsync(() => window.MouseDown(handle, MouseButton.Left));
        await _app.SettleAsync();
        await _app.OnUiAsync(() => window.MouseMove(row2, RawInputModifiers.LeftMouseButton));
        await _app.SettleAsync();
        var preview = await _app.OnUiAsync(() => table.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>()
            .Single(r => r.Classes.Contains("sheetFillPreview")).IsVisible);
        Assert.True(preview, "no dashed outline while dragging");
        await _app.ScreenshotAsync("fill-10-dragging");
        await _app.OnUiAsync(() => window.MouseUp(row2, MouseButton.Left, RawInputModifiers.LeftMouseButton));
        await _app.SettleAsync();
        await _app.OnUiAsync(() =>
        {
            Assert.Equal("150", Payment(1));
            Assert.Equal("150", Payment(2));
            Assert.Equal(string.Empty, Payment(3));
        });
        // The filled block is selected: rows 0..2 of the one column. The fill is one undo step, named after it.
        Assert.Equal(3, await _app.OnUiAsync(() => table.SelectedRowItems.Count));
        await _app.WaitUntilAsync(() =>
        {
            _app.Vm.EditMenu.Refresh();
            return _app.Vm.EditMenu.UndoMenuHeader(table)?.Contains("Заповнення «Оплата» (клітинок: 2)") == true;
        }, what: "the fill named as one undo step");

        // Row 4 holds 10: Ctrl-drag its dot down two rows → 11, 12.
        var row4 = await _app.OnUiAsync(() => CellCenter(table, 4, "payment"));
        await _app.OnUiAsync(() => window.MouseDown(row4, MouseButton.Left));
        await _app.OnUiAsync(() => window.MouseUp(row4, MouseButton.Left));
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => Handle(table).IsVisible, what: "the fill handle on row 4");
        var handle4 = await _app.OnUiAsync(() => HandleCenter(table));
        var row6 = await _app.OnUiAsync(() => CellCenter(table, 6, "payment"));
        await _app.OnUiAsync(() => window.MouseDown(handle4, MouseButton.Left, RawInputModifiers.Control));
        await _app.SettleAsync();
        await _app.OnUiAsync(() => window.MouseMove(row6, RawInputModifiers.LeftMouseButton | RawInputModifiers.Control));
        await _app.SettleAsync();
        await _app.OnUiAsync(() => window.MouseUp(row6, MouseButton.Left, RawInputModifiers.LeftMouseButton | RawInputModifiers.Control));
        await _app.SettleAsync();
        await _app.OnUiAsync(() =>
        {
            Assert.Equal("11", Payment(5));
            Assert.Equal("12", Payment(6));
            Assert.Equal(string.Empty, Payment(7));
        });

        // Esc during a drag writes nothing.
        await _app.OnUiAsync(() => window.MouseDown(row0, MouseButton.Left));
        await _app.OnUiAsync(() => window.MouseUp(row0, MouseButton.Left));
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => Handle(table).IsVisible, what: "the fill handle on row 0 again");
        var handle0 = await _app.OnUiAsync(() => HandleCenter(table));
        var row7 = await _app.OnUiAsync(() => CellCenter(table, 7, "payment"));
        await _app.OnUiAsync(() => window.MouseDown(handle0, MouseButton.Left));
        await _app.OnUiAsync(() => window.MouseMove(row7, RawInputModifiers.LeftMouseButton));
        await _app.SettleAsync();
        await _app.OnUiAsync(() => window.KeyPress(Key.Escape, RawInputModifiers.LeftMouseButton, PhysicalKey.Escape, null));
        await _app.OnUiAsync(() => window.MouseUp(row7, MouseButton.Left, RawInputModifiers.LeftMouseButton));
        await _app.SettleAsync();
        Assert.Equal(string.Empty, await _app.OnUiAsync(() => Payment(7)));

        // A double click on the dot fills down to the last row. (Row 0 is still the selection: the cancelled drag left it.)
        await _app.WaitUntilAsync(() => Handle(table).IsVisible, what: "the fill handle before the double click");
        var dot = await _app.OnUiAsync(() => HandleCenter(table));
        await _app.OnUiAsync(() =>
        {
            window.MouseDown(dot, MouseButton.Left);
            window.MouseUp(dot, MouseButton.Left);
            window.MouseDown(dot, MouseButton.Left);
            window.MouseUp(dot, MouseButton.Left);
        });
        await _app.SettleAsync();
        await _app.OnUiAsync(() =>
        {
            for (var r = 1; r < 8; r++)
                Assert.Equal("150", Payment(r));
        });

        // Ctrl+Z takes the whole double-click fill back at once.
        await _app.WaitUntilAsync(() =>
        {
            _app.Vm.EditMenu.Refresh();
            return _app.Vm.EditMenu.UndoMenuHeader(table)?.Contains("(клітинок: 7)") == true;
        }, what: "the double-click fill as one undo step");
        await _app.OnUiAsync(() => _app.Vm.EditMenu.UndoCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        // The page reloads its rows after an undo — «Оплата» is a competition-level field, so its step lives in the
        // roster's history and the page shows «Мандатка» for it: read the rows the page shows, by runner.
        IEnumerable<object> PageRows() => participants.IsRosterMode ? participants.Roster : participants.Participants;
        string PagePayment(int runner) => (string?)ReadPath(
            PageRows().Single(p => (string?)ReadPath(p, "FullName") == $"Бігун {runner:00}"), paymentPath) ?? string.Empty;
        try
        {
            await _app.WaitUntilAsync(() => PageRows().Count() == 8 && PagePayment(6) == "11" && PagePayment(8) == string.Empty,
                what: "the fill undone");
        }
        finally
        {
            _output.WriteLine("after undo: " + await _app.OnUiAsync(() =>
                string.Join(" | ", Enumerable.Range(1, PageRows().Count()).Select(PagePayment))));
        }
        await _app.OnUiAsync(() =>
        {
            Assert.Equal("150", PagePayment(3));
            Assert.Equal(string.Empty, PagePayment(4));
            Assert.Equal("10", PagePayment(5));
            Assert.Equal("12", PagePayment(7));
        });

        AssertNoUiErrors();
    }

    [Fact]
    public async Task FillingChipsCountsOnAndSkipsAChipSomeoneHolds()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_fill_chip"));
        await c.AddGroupAsync("Ч21", "31");
        var runners = new List<OrientPyx.BusinessLogic.Entities.Participant>();
        for (var i = 1; i <= 8; i++)
            runners.Add(await c.AddRunnerAsync($"Бігун {i:00}", i.ToString(), i switch { 1 => "2001001", 7 => "2001003", _ => "" }, "Ч21"));
        await OpenCompetitionAsync(c.Summary.Identifier);
        var (participants, table) = await OpenDayGridAsync(8);
        await ScrollToColumnAsync(table, ChipKey);
        string Chip(int row) => ((ParticipantDayRowViewModel)table.VisibleItems[row]!).Chip ?? string.Empty;
        await _app.OnUiAsync(() => _app.Vm.Toasts.Items.Clear());

        var window = _app.Window;
        var row0 = await _app.OnUiAsync(() => CellCenter(table, 0, ChipKey));
        await _app.OnUiAsync(() => window.MouseDown(row0, MouseButton.Left));
        await _app.OnUiAsync(() => window.MouseUp(row0, MouseButton.Left));
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => Handle(table).IsVisible, what: "the fill handle on the chip cell");
        var handle = await _app.OnUiAsync(() => HandleCenter(table));
        var row4 = await _app.OnUiAsync(() => CellCenter(table, 4, ChipKey));

        // No Ctrl, yet the chips count on (a copy would only collide): 2001002, 2001003, 2001004, 2001005 — but 2001003 is
        // Бігун 07's, so row 2 stays empty, without a question; one toast names it.
        await _app.OnUiAsync(() => window.MouseDown(handle, MouseButton.Left));
        await _app.SettleAsync();
        await _app.OnUiAsync(() => window.MouseMove(row4, RawInputModifiers.LeftMouseButton));
        await _app.SettleAsync();
        var tip = await _app.OnUiAsync(() => table.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.Classes.Contains("sheetFillTipHint")).Select(t => t.IsVisible).Single());
        Assert.False(tip, "the toggle hint shows on a column that never copies");
        await _app.OnUiAsync(() => window.MouseUp(row4, MouseButton.Left, RawInputModifiers.LeftMouseButton));
        await _app.SettleAsync();

        await _app.WaitUntilAsync(() => _app.Vm.Toasts.Items.Any(t => t.Title.Contains("пропущено 1")),
            what: "one toast about the skipped chip");
        await _app.SettleAsync();
        await _app.OnUiAsync(() =>
        {
            Assert.Null(_app.Vm.Dialogs.Current);
            var toast = _app.Vm.Toasts.Items.Single(t => t.Title.Contains("пропущено"));
            Assert.Contains("чіп 2001003 (Бігун 07)", toast.Message);
            Assert.Equal("2001002", Chip(1));
            Assert.Equal(string.Empty, Chip(2));
            Assert.Equal("2001004", Chip(3));
            Assert.Equal("2001005", Chip(4));
            Assert.Equal("2001003", Chip(6));
            _app.Vm.Toasts.Items.Clear();
        });

        // The store took the chips that were free, and left Бігун 07 his.
        var links = await Core.GetRequiredService<IEventStore>().GetParticipantDaysAsync(c.Summary.FolderPath, c.Day(1).Id);
        string Stored(int runner) => links.Single(l => l.ParticipantId == runners[runner - 1].Id).Chip;
        Assert.Equal(["2001001", "2001002", "", "2001004", "2001005", "", "2001003", ""], Enumerable.Range(1, 8).Select(Stored));
        Assert.Equal(1, await _app.OnUiAsync(() => participants.Participants.Count(p => p.Chip == "2001003")));
        AssertNoUiErrors();
    }

    [Fact]
    public async Task FillingTheBirthDateCopiesTheDate()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_fill_bd"));
        await c.AddGroupAsync("Ч21", "31");
        for (var i = 1; i <= 4; i++)
            await c.AddRunnerAsync($"Бігун {i:00}", i.ToString(), "", "Ч21");
        await OpenCompetitionAsync(c.Summary.Identifier);
        var (_, table) = await OpenDayGridAsync(4);
        DateTimeOffset? Born(int row) => ((ParticipantDayRowViewModel)table.VisibleItems[row]!).BirthDate;
        var date = new DateTimeOffset(2010, 3, 15, 0, 0, 0, TimeSpan.Zero);
        await _app.OnUiAsync(() => ((ParticipantDayRowViewModel)table.VisibleItems[0]!).BirthDate = date);
        await _app.SettleAsync();
        await ScrollToColumnAsync(table, BirthDateKey);

        var window = _app.Window;
        var row0 = await _app.OnUiAsync(() => CellCenter(table, 0, BirthDateKey));
        await _app.OnUiAsync(() => window.MouseDown(row0, MouseButton.Left));
        await _app.OnUiAsync(() => window.MouseUp(row0, MouseButton.Left));
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => Handle(table).IsVisible, what: "the fill handle on «ДН»");
        var handle = await _app.OnUiAsync(() => HandleCenter(table));
        var row2 = await _app.OnUiAsync(() => CellCenter(table, 2, BirthDateKey));
        await _app.OnUiAsync(() => window.MouseDown(handle, MouseButton.Left));
        await _app.SettleAsync();
        await _app.OnUiAsync(() => window.MouseMove(row2, RawInputModifiers.LeftMouseButton));
        await _app.SettleAsync();
        await _app.OnUiAsync(() => window.MouseUp(row2, MouseButton.Left, RawInputModifiers.LeftMouseButton));
        await _app.SettleAsync();
        await _app.OnUiAsync(() =>
        {
            Assert.Equal(date, Born(1));
            Assert.Equal(date, Born(2));
            Assert.NotEqual(date, Born(3)); // the builder's own birth date, untouched
        });
        AssertNoUiErrors();
    }

    [Fact]
    public async Task FillingTheStartTimeCopiesAndCtrlCountsMinutes()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_fill_start"));
        await c.AddGroupAsync("Ч21", "31");
        for (var i = 1; i <= 5; i++)
            await c.AddRunnerAsync($"Бігун {i:00}", i.ToString(), "", "Ч21", start: i == 1 ? new TimeSpan(10, 0, 0) : null);
        await OpenCompetitionAsync(c.Summary.Identifier);
        var (_, table) = await OpenDayGridAsync(5);
        string Start(int row) => ((ParticipantDayRowViewModel)table.VisibleItems[row]!).StartTimeText;
        var key = await _app.OnUiAsync(() => StartKey(table));
        _output.WriteLine($"start column key {key}");
        await ScrollToColumnAsync(table, key);

        var window = _app.Window;
        async Task DragAsync(int from, int to, RawInputModifiers mods)
        {
            // A click on the focused cell would open its editor (and hide the dot): step onto another row first.
            var elsewhere = await _app.OnUiAsync(() => CellCenter(table, from == 0 ? 1 : 0, key));
            await _app.OnUiAsync(() => window.MouseDown(elsewhere, MouseButton.Left));
            await _app.OnUiAsync(() => window.MouseUp(elsewhere, MouseButton.Left));
            await _app.SettleAsync();
            var cell = await _app.OnUiAsync(() => CellCenter(table, from, key));
            await _app.OnUiAsync(() => window.MouseDown(cell, MouseButton.Left));
            await _app.OnUiAsync(() => window.MouseUp(cell, MouseButton.Left));
            await _app.SettleAsync();
            await _app.WaitUntilAsync(() => Handle(table).IsVisible, what: $"the fill handle on start row {from}");
            var handle = await _app.OnUiAsync(() => HandleCenter(table));
            var target = await _app.OnUiAsync(() => CellCenter(table, to, key));
            await _app.OnUiAsync(() => window.MouseDown(handle, MouseButton.Left, mods));
            await _app.SettleAsync();
            await _app.OnUiAsync(() => window.MouseMove(target, RawInputModifiers.LeftMouseButton | mods));
            await _app.SettleAsync();
            await _app.OnUiAsync(() => window.MouseUp(target, MouseButton.Left, RawInputModifiers.LeftMouseButton | mods));
            await _app.SettleAsync();
        }

        await DragAsync(0, 2, RawInputModifiers.None);
        _output.WriteLine("after copy: " + await _app.OnUiAsync(() => string.Join(" | ", Enumerable.Range(0, 5).Select(Start))));
        await _app.OnUiAsync(() =>
        {
            Assert.Equal("10:00:00", Start(1));
            Assert.Equal("10:00:00", Start(2));
            Assert.Equal(string.Empty, Start(3));
        });

        await DragAsync(2, 4, RawInputModifiers.Control);
        _output.WriteLine("after series: " + await _app.OnUiAsync(() => string.Join(" | ", Enumerable.Range(0, 5).Select(Start))));
        await _app.OnUiAsync(() =>
        {
            Assert.Equal("10:01:00", Start(3));
            Assert.Equal("10:02:00", Start(4));
        });
        AssertNoUiErrors();
    }

    private static string StartKey(SheetTable table)
    {
        foreach (var d in table.GetVisualDescendants())
        {
            if (d.GetType().Name != "SheetCell")
                continue;
            var column = (SheetColumn)d.GetType().GetProperty("Column")!.GetValue(d)!;
            if (column.Kind == SheetCellKind.StartTimeText)
                return column.Key;
        }
        throw new InvalidOperationException("no start time column");
    }

    // Every column that shows the dot must take what the fill writes: a paste path that ends on a writable string (a
    // date for the birth date), a bool for a flag column. A path onto a TimeSpan / number silently wrote nothing.
    [Fact]
    public async Task EveryPasteColumnOfBothParticipantTablesTakesTheWrite()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_fill_paths"), dayCount: 2);
        await c.AddGroupAsync("Ч21", "31");
        await c.AddRunnerAsync("Бігун 01", "1", "2001001", "Ч21", start: new TimeSpan(10, 0, 0));
        await OpenCompetitionAsync(c.Summary.Identifier);
        var (participants, table) = await OpenDayGridAsync(1);
        var problems = await _app.OnUiAsync(() => PasteProblems(table));

        await _app.OnUiAsync(() => participants.SelectedDay = participants.DayOptions.First(d => d.IsRoster));
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => participants.IsRosterMode && participants.Roster.Count == 1, what: "the roster");
        var roster = await _app.OnUiAsync(() =>
            _app.Window.GetVisualDescendants().OfType<SheetTable>().Single(t => t.Name == "RosterTable"));
        await _app.WaitUntilAsync(() => roster.VisibleItems.Count == 1, what: "the roster shows the row");
        await _app.SettleAsync();
        problems.AddRange(await _app.OnUiAsync(() => PasteProblems(roster)));

        Assert.True(problems.Count == 0, "paste columns that write nothing:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        AssertNoUiErrors();
    }

    private static List<string> PasteProblems(SheetTable table)
    {
        var problems = new List<string>();
        var row = table.VisibleItems[0]!;
        var bands = (System.Collections.IEnumerable)typeof(SheetTable)
            .GetField("_visibleBands", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(table)!;
        var checkedCount = 0;
        foreach (SheetBand band in bands)
            foreach (var column in band.Columns)
            {
                if (column.PastePath is not { } path || column.IsComboPaste)
                    continue;
                checkedCount++;
                var target = PathTarget(row, path);
                var ok = target is { CanWrite: true } prop && (column.CheckPaste
                    ? prop.PropertyType == typeof(bool) || prop.PropertyType == typeof(bool?)
                    : prop.PropertyType == typeof(string) || prop.PropertyType == typeof(DateTimeOffset?));
                if (!ok)
                    problems.Add($"{column.Key} → {path} ({target?.PropertyType.Name ?? "no property"})");
            }
        Assert.True(checkedCount > 5, "too few paste columns found");
        return problems;
    }

    // The property a paste path ends on («Days[1].StartTimeText», «Fields[gender].Text»), like the table resolves it.
    private static PropertyInfo? PathTarget(object row, string path)
    {
        var segments = path.Split('.');
        object? current = row;
        for (var i = 0; i < segments.Length - 1 && current is not null; i++)
        {
            var segment = segments[i];
            var bracket = segment.IndexOf('[');
            if (bracket < 0)
            {
                current = current.GetType().GetProperty(segment)?.GetValue(current);
                continue;
            }
            var owner = current.GetType().GetProperty(segment[..bracket])?.GetValue(current);
            var inner = segment[(bracket + 1)..].TrimEnd(']');
            current = owner is System.Collections.IList list && int.TryParse(inner, out var index)
                ? (index < list.Count ? list[index] : null)
                : owner?.GetType().GetProperty("Item", [typeof(string)])?.GetValue(owner, [inner]);
        }
        return current?.GetType().GetProperty(segments[^1], BindingFlags.Public | BindingFlags.Instance);
    }

    // A live refresh (another station's write, a save's change event) that is reading while the operator edits must not
    // paint the value it read over the edit: the edit's save has not landed, so what it read is older.
    [Fact]
    public async Task AnEditMadeWhileThePageReloadsIsNotPaintedOver()
    {
        // Two days: a one-day competition's refresh goes back to «Мандатка» (the roster is its main view).
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_reload_race"), dayCount: 2);
        await c.AddGroupAsync("Ч21", "31");
        for (var i = 1; i <= 3; i++)
            await c.AddRunnerAsync($"Бігун {i:00}", i.ToString(), "", "Ч21");
        await OpenCompetitionAsync(c.Summary.Identifier);
        var (participants, _) = await OpenDayGridAsync(3);
        var reload = typeof(ParticipantsViewModel).GetMethod("ReloadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var shown = await await _app.OnUiAsync(async () =>
        {
            var row = participants.Participants[1];
            var running = (Task)reload.Invoke(participants, [CancellationToken.None])!;
            // The reload is reading off the UI thread now; the operator types meanwhile.
            row.Payment = "777";
            await running;
            return $"{row.Payment} (day mode {participants.IsDayMode}, same row {participants.Participants.Contains(row)})";
        });
        Assert.Equal("777 (day mode True, same row True)", shown);
        await _app.OnUiAsync(() => participants.FlushPendingWritesAsync());
        AssertNoUiErrors();
    }

    private const string BirthDateKey = "id:Participants.Col.BirthDate";
    private const string ChipKey = "id:Participants.Col.Chip";

    private async Task<(ParticipantsViewModel Page, SheetTable Table)> OpenDayGridAsync(int rows)
    {
        await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var participants = Assert.IsType<ParticipantsViewModel>(Shell().SelectedPage);
        if (participants.IsRosterMode)
        {
            await _app.OnUiAsync(() => participants.SelectedDay = participants.DayOptions.First(d => !d.IsRoster));
            await _app.SettleAsync();
        }
        await _app.WaitUntilAsync(() => participants.IsDayMode && participants.Participants.Count == rows, what: $"{rows} day rows");
        var table = await _app.OnUiAsync(() =>
            _app.Window.GetVisualDescendants().OfType<SheetTable>().Single(t => t.Name == "DayTable"));
        await _app.WaitUntilAsync(() => table.VisibleItems.Count == rows, what: "day table shows the rows");
        await _app.SettleAsync();
        return (participants, table);
    }

    // Scrolls the body so the column's cells are on screen (a click right of the window's edge misses).
    private async Task ScrollToColumnAsync(SheetTable table, string columnKey)
    {
        await _app.OnUiAsync(() =>
        {
            var scroll = BodyScroll(table);
            var centre = CellCenter(table, 0, columnKey);
            var viewportLeft = scroll.TranslatePoint(new Point(0, 0), TopLevel.GetTopLevel(table)!)!.Value.X;
            var target = scroll.Offset.X + (centre.X - viewportLeft) - scroll.Viewport.Width / 2;
            scroll.Offset = new Vector(Math.Clamp(target, 0, Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width)), 0);
        });
        await _app.SettleAsync();
        await _app.SettleAsync();
    }

    private static ScrollViewer BodyScroll(SheetTable table) =>
        (ScrollViewer)typeof(SheetTable).GetField("_bodyScroll", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(table)!;

    private static Border Handle(SheetTable table) =>
        table.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("sheetFillHandle"));

    private static Point HandleCenter(SheetTable table)
    {
        var handle = Handle(table);
        return handle.TranslatePoint(new Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), TopLevel.GetTopLevel(table)!)
            ?? throw new InvalidOperationException("handle not in the tree");
    }

    private static string PaymentPastePath(SheetTable table)
    {
        foreach (var d in table.GetVisualDescendants())
        {
            if (d.GetType().Name != "SheetCell")
                continue;
            var column = (SheetColumn)d.GetType().GetProperty("Column")!.GetValue(d)!;
            if (column.SummaryPath == "Payment" && column.PastePath is { } path)
                return path;
        }
        throw new InvalidOperationException("no payment column");
    }

    private static object? ReadPath(object row, string path) =>
        row.GetType().GetProperty(path, BindingFlags.Public | BindingFlags.Instance)!.GetValue(row);

    private static void WritePath(object row, string path, string value) =>
        row.GetType().GetProperty(path, BindingFlags.Public | BindingFlags.Instance)!.SetValue(row, value);

    private static Control Cell(SheetTable table, int rowIndex, string columnKey)
    {
        var row = table.VisibleItems[rowIndex];
        foreach (var d in table.GetVisualDescendants())
        {
            if (d.GetType().Name != "SheetCell" || d is not Control cell || !ReferenceEquals(cell.DataContext, row) || !cell.IsEffectivelyVisible)
                continue;
            var column = (SheetColumn)d.GetType().GetProperty("Column")!.GetValue(d)!;
            var matches = columnKey == "payment" ? column.SummaryPath == "Payment" : column.Key == columnKey;
            if (matches)
                return cell;
        }
        throw new InvalidOperationException($"no realized cell for row {rowIndex} / column {columnKey}");
    }

    private static Point CellCenter(SheetTable table, int rowIndex, string columnKey)
    {
        var cell = Cell(table, rowIndex, columnKey);
        return cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), TopLevel.GetTopLevel(table)!)
            ?? throw new InvalidOperationException("cell not in the tree");
    }

    private static Point CellCorner(SheetTable table, int rowIndex, string columnKey)
    {
        var cell = Cell(table, rowIndex, columnKey);
        return cell.TranslatePoint(new Point(cell.Bounds.Width, cell.Bounds.Height), TopLevel.GetTopLevel(table)!)
            ?? throw new InvalidOperationException("cell not in the tree");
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
