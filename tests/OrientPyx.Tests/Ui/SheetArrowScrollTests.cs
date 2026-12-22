using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// An arrow key on the last (or first) visible row scrolls the table by one row. It used to lag: the body asked the
/// ListBox to scroll to a row not yet realized, which Avalonia treats as a jump — every realized row was recycled and
/// built anew, a whole screen of rows per key press. Now the body moves by a row and builds only the row that comes in
/// (or, leaving the buffer of rows past the viewport, the buffer's next stretch).
/// The walk must not keep memory either: every discarded row once stayed alive (~1 MB a row, ~6 GB on a host after an
/// hour of «Мандатка») — the table held its lock binding and the rental-chip registry its chip cells.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SheetArrowScrollTests
{
    private const int Runners = 30;

    private readonly HeadlessApp _app;
    private readonly ITestOutputHelper _output;

    public SheetArrowScrollTests(HeadlessApp app, ITestOutputHelper output)
    {
        _app = app;
        _output = output;
    }

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArrowPastTheViewport_BuildsOnlyTheIncomingRow(bool roster)
    {
        var table = await OpenTableAsync(roster);
        var window = _app.Window;
        var body = await _app.OnUiAsync(() => table.GetVisualDescendants().OfType<ListBox>().First());
        var scroll = await _app.OnUiAsync(() => body.GetVisualDescendants().OfType<ScrollViewer>().First());
        var first = await _app.OnUiAsync(() => CellCenter(table, 0));
        await _app.OnUiAsync(() => window.MouseDown(first, MouseButton.Left));
        await _app.OnUiAsync(() => window.MouseUp(first, MouseButton.Left));
        await _app.SettleAsync();
        var before = Managed();
        // The body keeps a small buffer of rows past the viewport (CacheLength): a step inside it builds nothing, and the
        // step that leaves it builds the next stretch of the buffer at once — frames, filled when idle; far from a screen.
        var maxBuilt = await _app.OnUiAsync(() =>
            Math.Max(2, (int)Math.Ceiling(scroll.Viewport.Height / body.GetRealizedContainers().First().Bounds.Height * 0.5)));

        var expected = 0;
        var scrolledSteps = 0;
        async Task PressAsync(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            var step = await _app.OnUiAsync(() =>
            {
                var before = Rows(body);
                var offset = scroll.Offset.Y;
                var sw = Stopwatch.StartNew();
                window.KeyPress(key, modifiers, key == Key.Down ? PhysicalKey.ArrowDown : PhysicalKey.ArrowUp, null);
                Dispatcher.UIThread.RunJobs();
                var ms = sw.Elapsed.TotalMilliseconds;
                var built = Rows(body).Count(r => !before.Contains(r));
                return (built, ms, scrolled: Math.Abs(scroll.Offset.Y - offset) > 0.1);
            });
            await _app.SettleAsync();
            if (step.scrolled)
                scrolledSteps++;
            _output.WriteLine($"{key} {modifiers}: {step.ms:0} ms, rows built {step.built}{(step.scrolled ? ", scrolled" : "")}");
            Assert.True(step.built <= maxBuilt, $"{key} {modifiers} built {step.built} rows, more than {maxBuilt} (scrolled: {step.scrolled})");
        }

        // Down to the last row and back up to the first: both ends of the list included.
        for (var i = 0; i < Runners - 1; i++)
        {
            await PressAsync(Key.Down);
            expected++;
            await AssertOnRowAsync(table, body, expected);
        }
        for (var i = 0; i < Runners - 1; i++)
        {
            await PressAsync(Key.Up);
            expected--;
            await AssertOnRowAsync(table, body, expected);
        }
        Assert.True(scrolledSteps >= Runners / 2, $"the table scrolled on {scrolledSteps} key presses only");
        // Some rows let go of the screen are still held at the moment of a reading — 1 to 18 MB, up and down from walk to walk,
        // however many walks. A leak only grows, by every walk: so when a reading is over the limit walk again, and the lowest
        // reading, against ONE walk's key presses, is what the table keeps.
        const int limit = 100 * 1024;
        var perPress = double.MaxValue;
        for (var attempt = 0; attempt < 8 && perPress >= limit; attempt++)
        {
            if (attempt > 0)
            {
                for (var i = 0; i < Runners - 1; i++)
                    await PressAsync(Key.Down);
                for (var i = 0; i < Runners - 1; i++)
                    await PressAsync(Key.Up);
            }
            perPress = Math.Min(perPress, (Managed() - before) / (2.0 * (Runners - 1)));
        }
        _output.WriteLine($"{perPress / 1024.0:0} KB kept per key press");
        Assert.True(perPress < limit, $"an arrow key keeps {perPress / 1024.0:0} KB");

        // Shift+Down past the viewport grows the selection the same cheap way.
        const int extend = 15;
        for (var i = 0; i < extend; i++)
            await PressAsync(Key.Down, RawInputModifiers.Shift);
        Assert.Equal(extend + 1, await _app.OnUiAsync(() => table.SelectedRowItems.Count));
        Assert.True(await _app.OnUiAsync(() => body.ContainerFromIndex(extend) is Control { IsEffectivelyVisible: true }),
            "the selection's last row is on screen");
    }

    private async Task AssertOnRowAsync(SheetTable table, ListBox body, int index)
    {
        var (selected, focused) = await _app.OnUiAsync(() =>
        {
            var focus = TopLevel.GetTopLevel(table)!.FocusManager!.GetFocusedElement() as Control;
            return (IndexOf(table, body.SelectedItem), focus?.GetType().Name == "SheetCell" ? IndexOf(table, focus.DataContext) : -1);
        });
        Assert.Equal(index, selected);
        Assert.Equal(index, focused);
    }

    private static long Managed()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static HashSet<object> Rows(ListBox body) =>
        body.GetRealizedContainers().OfType<ListBoxItem>()
            .Select(c => (object?)c.Presenter?.Child).OfType<object>()
            .ToHashSet(ReferenceEqualityComparer.Instance);

    private static int IndexOf(SheetTable table, object? item)
    {
        for (var i = 0; i < table.VisibleItems.Count; i++)
            if (ReferenceEquals(table.VisibleItems[i], item))
                return i;
        return -1;
    }

    private async Task<SheetTable> OpenTableAsync(bool roster)
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next(roster ? "ui_arrr" : "ui_arrd"), dayCount: 2);
        for (var g = 0; g < 5; g++)
            await c.AddGroupAsync($"Ж{12 + g * 2}", "31-32");
        for (var i = 1; i <= Runners; i++)
            await c.AddRunnerAsync($"Бігунка {i:00}", i.ToString(), (200000 + i).ToString(), $"Ж{12 + (i % 5) * 2}");
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<ParticipantsViewModel>(Shell().SelectedPage);
        var wanted = await _app.OnUiAsync(() => page.DayOptions.First(d => d.IsRoster == roster));
        if (await _app.OnUiAsync(() => page.SelectedDay != wanted))
        {
            await _app.OnUiAsync(() => page.SelectedDay = wanted);
            await _app.SettleAsync();
        }
        await _app.WaitUntilAsync(() => (roster ? page.Roster.Count : page.Participants.Count) == Runners, what: "rows loaded");
        var name = roster ? "RosterTable" : "DayTable";
        var table = await _app.OnUiAsync(() => _app.Window.GetVisualDescendants().OfType<SheetTable>().Single(t => t.Name == name));
        await _app.WaitUntilAsync(() => table.VisibleItems.Count == Runners, what: "table rows");
        await _app.SettleAsync();
        return table;
    }

    private static Point CellCenter(SheetTable table, int rowIndex)
    {
        var row = table.VisibleItems[rowIndex];
        foreach (var d in table.GetVisualDescendants())
        {
            if (d.GetType().Name != "SheetCell" || d is not Control cell || !ReferenceEquals(cell.DataContext, row))
                continue;
            var column = d.GetType().GetProperty("Column")!.GetValue(d)!;
            if (column.GetType().GetProperty("ShowCount")!.GetValue(column) is true)
                return cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), TopLevel.GetTopLevel(table)!)
                       ?? throw new InvalidOperationException("cell not in the tree");
        }
        throw new InvalidOperationException($"no realized «Номер» cell for row {rowIndex}");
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
}
