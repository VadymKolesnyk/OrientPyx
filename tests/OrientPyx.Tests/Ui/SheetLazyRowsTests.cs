using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// Lazy rows (SheetTable.LazyRows.cs): a row that comes while the body scrolls is a frame — its cells without their
/// controls — as tall as a filled row, and is filled when the dispatcher is idle; reading a frame cell's Content fills
/// its row; the buffer around the viewport is filled ahead, so a slow scroll meets filled rows.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SheetLazyRowsTests
{
    private const int Runners = 80;

    private readonly HeadlessApp _app;

    public SheetLazyRowsTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RowsThatComeWhileScrolling_AreFramesOfTheSameHeight_FilledWhenIdle(bool roster)
    {
        var (_, table) = await OpenTableAsync(roster);
        var (body, scroll) = await PartsAsync(table);
        var rowHeight = await _app.OnUiAsync(() => body.GetRealizedContainers().First().Bounds.Height);

        // A jump of two screens: every row of the new screen comes while the body scrolls.
        var arrived = await _app.OnUiAsync(() =>
        {
            scroll.Offset = new Vector(0, scroll.Viewport.Height * 2);
            _app.Window.UpdateLayout();
            return OnScreen(body, scroll).Select(r => (Frame: IsFrame(r), r.Bounds.Height)).ToList();
        });
        Assert.NotEmpty(arrived);
        Assert.All(arrived, r => Assert.True(r.Frame, "a row that came while scrolling was built whole"));
        Assert.All(arrived, r => Assert.Equal(rowHeight, r.Height, 2));

        await _app.SettleAsync();
        var (frames, names) = await _app.OnUiAsync(() => (
            body.GetRealizedContainers().Count(IsFrame),
            OnScreen(body, scroll).Select(r => CellLabels.Of(r).Any(l => l.Text?.StartsWith("Бігун") == true)).ToList()));
        Assert.Equal(0, frames);
        Assert.All(names, shown => Assert.True(shown, "a filled row shows no name"));
    }

    // An added «Мандатка» row rebuilds the columns, often right after the scroll to the row added before it: frames lower than
    // the filled rows then grew when filled and pushed the row scrolled to off the screen.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ColumnsRebuiltWhileScrolling_RowsHaveTheirFullHeightAtOnce(bool roster)
    {
        var (_, table) = await OpenTableAsync(roster);
        var (body, scroll) = await PartsAsync(table);
        var rowHeight = await _app.OnUiAsync(() => body.GetRealizedContainers().First().Bounds.Height);

        var heights = await _app.OnUiAsync(() =>
        {
            scroll.Offset = new Vector(0, scroll.Viewport.Height * 2);
            _app.Window.UpdateLayout();
            table.Rebuild();
            _app.Window.UpdateLayout();
            return OnScreen(body, scroll).Select(r => r.Bounds.Height).ToList();
        });
        Assert.NotEmpty(heights);
        Assert.All(heights, h => Assert.Equal(rowHeight, h, 2));
        await _app.SettleAsync();
    }

    [Fact]
    public async Task ReadingAFrameCellsContent_FillsItsRow()
    {
        var (_, table) = await OpenTableAsync(roster: true);
        var (body, scroll) = await PartsAsync(table);
        var (before, content, after) = await _app.OnUiAsync(() =>
        {
            scroll.Offset = new Vector(0, scroll.Viewport.Height * 2);
            _app.Window.UpdateLayout();
            var row = OnScreen(body, scroll).First(IsFrame);
            var cell = Cells(row).First();
            var wasFrame = IsFrame(row);
            var control = cell.GetType().GetProperty("Content")!.GetValue(cell);
            return (wasFrame, control, IsFrame(row));
        });
        Assert.True(before);
        Assert.NotNull(content);
        Assert.False(after, "the rest of the row stayed a frame");
        await _app.SettleAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheBufferIsFilledAhead_AScrollByARowMeetsAFilledRow(bool roster)
    {
        var (_, table) = await OpenTableAsync(roster);
        var (body, scroll) = await PartsAsync(table);
        var (realized, shown, frames) = await _app.OnUiAsync(() =>
            (body.GetRealizedContainers().Count(), OnScreen(body, scroll).Count, body.GetRealizedContainers().Count(IsFrame)));
        Assert.True(realized > shown, $"no buffer: {realized} rows realized, {shown} on screen");
        Assert.Equal(0, frames);

        var arrived = await _app.OnUiAsync(() =>
        {
            var row = body.GetRealizedContainers().First().Bounds.Height;
            scroll.Offset = new Vector(0, scroll.Offset.Y + row * 2);
            _app.Window.UpdateLayout();
            return OnScreen(body, scroll).Count(IsFrame);
        });
        Assert.Equal(0, arrived);
        await _app.SettleAsync();
    }

    private static List<Control> OnScreen(ListBox body, ScrollViewer scroll) =>
        body.GetRealizedContainers().Where(c => c.IsVisible && c.TranslatePoint(default, scroll) is { } p
                                                 && p.Y < scroll.Viewport.Height && p.Y + c.Bounds.Height > 0).ToList();

    private static IEnumerable<Decorator> Cells(Control container) =>
        container.GetVisualDescendants().OfType<Decorator>().Where(d => d.GetType().Name == "SheetCell");

    private static bool IsFrame(Control container) => Cells(container).Any(c => c.Child is null);

    private Task<(ListBox Body, ScrollViewer Scroll)> PartsAsync(SheetTable table) => _app.OnUiAsync(() =>
    {
        var body = table.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "PART_Body");
        return (body, body.GetVisualDescendants().OfType<ScrollViewer>().First());
    });

    private async Task<(ParticipantsViewModel Page, SheetTable Table)> OpenTableAsync(bool roster)
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next(roster ? "ui_lazyr" : "ui_lazyd"), dayCount: 2);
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
