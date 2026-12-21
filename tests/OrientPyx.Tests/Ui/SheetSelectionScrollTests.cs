using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// The table scrolls to its selected row only when another row is selected, once. The ListBox's own auto-scroll
/// scrolled on every shift of the selected row's INDEX: a reload that reorders rows (RowSync moves — «Мандатка» after a
/// Ctrl+Z that put back cleared names) queued a scroll per move to a stale index, each one a jump that rebuilt every
/// visible row — the window froze for a minute and more after the undo.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SheetSelectionScrollTests
{
    private const int Runners = 60;

    private readonly HeadlessApp _app;

    public SheetSelectionScrollTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReorderedRows_LeaveTheViewWhereItIs_AnotherSelectedRowIsScrolledTo(bool roster)
    {
        var (page, table) = await OpenTableAsync(roster);
        var body = await _app.OnUiAsync(() => table.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "PART_Body"));
        var scroll = await _app.OnUiAsync(() => body.GetVisualDescendants().OfType<ScrollViewer>().First());
        await ClickNumberCellAsync(table, 2);
        var selected = await _app.OnUiAsync(() => body.SelectedItem);
        Assert.Same(await _app.OnUiAsync(() => table.VisibleItems[2]), selected);

        // A reload that moves the rows around the selected one, the way RowSync merges a reordered list. The view is
        // rebuilt once at most (the table re-sorts its rows on a change of the source), never a screen per move.
        var screen = await _app.OnUiAsync(() => body.GetRealizedContainers().Count());
        var prepared = 0;
        void OnPrepared(object? sender, ContainerPreparedEventArgs e) => prepared++;
        await _app.OnUiAsync(() => body.ContainerPrepared += OnPrepared);
        await _app.OnUiAsync(() =>
        {
            var rows = roster ? (IList)page.Roster : page.Participants;
            var move = rows.GetType().GetMethod("Move")!;
            for (var i = 0; i < 40; i++)
                move.Invoke(rows, [rows.Count - 1, 0]);
            Dispatcher.UIThread.RunJobs();
            _app.Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        });
        await _app.SettleAsync();
        await _app.OnUiAsync(() => body.ContainerPrepared -= OnPrepared);
        Assert.Equal(0, await _app.OnUiAsync(() => scroll.Offset.Y));
        Assert.Same(selected, await _app.OnUiAsync(() => body.SelectedItem));
        Assert.True(prepared <= 2 * screen, $"40 moves prepared {prepared} rows, the screen holds {screen}");

        // Another row selected by the page (the row an undo touched): shown, once.
        var target = await _app.OnUiAsync(() => table.VisibleItems[Runners - 5]);
        await _app.OnUiAsync(() => table.SelectedItem = target);
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => OnScreen(body, scroll, target), what: "the selected row scrolled into view");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DraggingTheScrollbar_KeepsTheCurrentCellOutlined(bool roster)
    {
        var (_, table) = await OpenTableAsync(roster);
        var body = await _app.OnUiAsync(() => table.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "PART_Body"));
        var scroll = await _app.OnUiAsync(() => body.GetVisualDescendants().OfType<ScrollViewer>().First());
        await ClickNumberCellAsync(table, 3);
        var row = await _app.OnUiAsync(() => table.VisibleItems[3]);
        Assert.True(await _app.OnUiAsync(() => AnchorFocused(table, row)), "the clicked cell has the focus");

        var thumb = await _app.OnUiAsync(() => scroll.GetVisualDescendants().OfType<ScrollBar>()
            .First(b => b.Orientation == Orientation.Vertical).GetVisualDescendants().OfType<Thumb>().First());
        var start = await _app.OnUiAsync(() => thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), _app.Window)!.Value);
        await _app.OnUiAsync(() => _app.Window.MouseDown(start, MouseButton.Left));
        await _app.SettleAsync();
        Assert.True(await _app.OnUiAsync(() => AnchorFocused(table, row)), "pressing the scrollbar kept the current cell");
        var moved = start + new Point(0, 4);
        await _app.OnUiAsync(() => _app.Window.MouseMove(moved, RawInputModifiers.LeftMouseButton));
        await _app.OnUiAsync(() => _app.Window.MouseUp(moved, MouseButton.Left));
        await _app.SettleAsync();
        Assert.True(await _app.OnUiAsync(() => scroll.Offset.Y) > 0, "the drag scrolled");
        Assert.True(await _app.OnUiAsync(() => AnchorFocused(table, row)), "after the drag the current cell still has the focus");
    }

    private static bool AnchorFocused(SheetTable table, object row) =>
        TopLevel.GetTopLevel(table)!.FocusManager!.GetFocusedElement() is Control focused
        && focused.GetType().Name == "SheetCell" && ReferenceEquals(focused.DataContext, row)
        && focused.Classes.Contains(":focus");

    private static bool OnScreen(ListBox body, ScrollViewer scroll, object item)
    {
        if (body.ContainerFromItem(item) is not Control row || !row.IsEffectivelyVisible)
            return false;
        var top = row.TranslatePoint(default, scroll);
        return top is { } at && at.Y >= -0.5 && at.Y + row.Bounds.Height <= scroll.Viewport.Height + 0.5;
    }

    private async Task ClickNumberCellAsync(SheetTable table, int rowIndex)
    {
        var point = await _app.OnUiAsync(() =>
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
        });
        await _app.OnUiAsync(() => _app.Window.MouseDown(point, MouseButton.Left));
        await _app.OnUiAsync(() => _app.Window.MouseUp(point, MouseButton.Left));
        await _app.SettleAsync();
    }

    private async Task<(ParticipantsViewModel Page, SheetTable Table)> OpenTableAsync(bool roster)
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next(roster ? "ui_selscr" : "ui_selscd"), dayCount: 2);
        for (var g = 0; g < 5; g++)
            await c.AddGroupAsync($"Ч{12 + g * 2}", "31-32");
        for (var i = 1; i <= Runners; i++)
            await c.AddRunnerAsync($"Бігун {i:00}", i.ToString(), (300000 + i).ToString(), $"Ч{12 + (i % 5) * 2}");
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
        return (page, table);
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
