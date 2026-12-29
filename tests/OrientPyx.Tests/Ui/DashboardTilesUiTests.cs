using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.Views.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>The dashboard's tiles fill the whole width at any window size: no empty place at the right, equal gaps.</summary>
[Collection(AppCollection.Name)]
public sealed class DashboardTilesUiTests
{
    private const double Gap = 10;
    private readonly HeadlessApp _app;

    public DashboardTilesUiTests(HeadlessApp app) => _app = app;

    [Fact]
    public async Task TilesFillTheWidthAtAnyWindowSize()
    {
        await AssertTilesAsync(TestEnvironment.Instance.SyntheticId, "dashboard-tiles", grids: 2);
    }

    /// <summary>Before the first finish «Підготовка дня» is there too, its steps in the same grid.</summary>
    [Fact]
    public async Task PreparationStepsFillTheWidthToo()
    {
        var c = await CompetitionBuilder.CreateAsync(TestEnvironment.Instance.Services, TestIds.Next("ui_tiles"));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("A", "31");
        await c.AddRunnerAsync("Runner", "", "", "A");
        await AssertTilesAsync(c.Summary.Identifier, "dashboard-prepare", grids: 3);
    }

    private async Task AssertTilesAsync(string identifier, string shot, int grids)
    {
        await OpenCompetitionAsync(identifier);
        await _app.OnUiAsync(() => _app.Vm.OpenDashboardCommand.Execute(null));
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => Grids().Count == grids, what: $"{grids} groups of tiles");
        var (width, height) = await _app.OnUiAsync(() => (_app.Window.Width, _app.Window.Height));
        try
        {
            foreach (var (w, h) in new[] { (760.0, 480.0), (1000.0, 640.0), (1440.0, 900.0), (2560.0, 1300.0) })
            {
                await _app.OnUiAsync(() => { _app.Window.Width = w; _app.Window.Height = h; });
                await _app.SettleAsync();
                await _app.OnUiAsync(() =>
                {
                    foreach (var grid in Grids())
                        AssertFilled(grid);
                    AssertRightEdge();
                });
                await _app.ScreenshotAsync($"{shot}-{w}");
            }
        }
        finally
        {
            await _app.OnUiAsync(() => { _app.Window.Width = width; _app.Window.Height = height; });
            await _app.SettleAsync();
        }
        AssertNoUiErrors();
    }

    private List<TileGrid> Grids() =>
        _app.Window.GetVisualDescendants().OfType<DashboardView>()
            .SelectMany(p => p.GetVisualDescendants().OfType<TileGrid>())
            .Where(g => g.IsEffectivelyVisible)
            .ToList();

    /// <summary>The cards end where the page does; beside a scrollbar, 6 px before it.</summary>
    private void AssertRightEdge()
    {
        var page = _app.Window.GetVisualDescendants().OfType<DashboardView>().Single(p => p.IsEffectivelyVisible);
        var scroll = page.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Classes.Contains("cards"));
        var cards = (Control)scroll.Content!;
        var bar = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Name == "PART_VerticalScrollBar");
        double Right(Control c) => c.TranslatePoint(new Point(c.Bounds.Width, 0), page)!.Value.X;

        if (bar.IsVisible)
            Assert.Equal(6, bar.TranslatePoint(default, page)!.Value.X - Right(cards), 1.0);
        Assert.Equal(page.Bounds.Width, bar.IsVisible ? Right(bar) : Right(cards), 1.0);
    }

    private static void AssertFilled(TileGrid grid)
    {
        var bottom = -Gap;
        foreach (var row in grid.Children.Where(c => c.IsVisible).GroupBy(c => c.Bounds.Top).OrderBy(r => r.Key))
        {
            var tiles = row.OrderBy(c => c.Bounds.Left).ToList();
            Assert.Equal(bottom + Gap, row.Key, 1.0);
            Assert.Equal(0, tiles[0].Bounds.Left, 1.0);
            Assert.InRange(tiles[^1].Bounds.Right, grid.Bounds.Width - 1, grid.Bounds.Width + 0.01);
            foreach (var (left, right) in tiles.Zip(tiles.Skip(1)))
                Assert.Equal(Gap, right.Bounds.Left - left.Bounds.Right, 1.0);
            Assert.All(tiles, t => Assert.Equal(tiles[0].Bounds.Height, t.Bounds.Height, 1.0));
            bottom = tiles[0].Bounds.Bottom;
        }
        Assert.Equal(grid.Bounds.Height, bottom, 1.0);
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

    private void AssertNoUiErrors()
    {
        if (_app.UiErrors.Count == 0)
            return;
        var text = string.Join(Environment.NewLine, _app.UiErrors.Select(e => e.ToString()));
        _app.UiErrors.Clear();
        Assert.Fail("The UI thread reported an exception:" + Environment.NewLine + text);
    }
}
