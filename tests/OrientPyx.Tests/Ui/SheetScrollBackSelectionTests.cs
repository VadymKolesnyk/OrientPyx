using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Tests.Support;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// A selection scrolled out of the viewport and back must still show: the virtualizing body builds the rows that
/// come back anew, and their cells must pick up the range wash (and the anchor cell its focus outline) again.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SheetScrollBackSelectionTests(HeadlessApp app, ITestOutputHelper output)
{
    public sealed class Row(string number, string name)
    {
        public string Number { get; } = number;
        public string Name { get; } = name;
    }

    [Fact]
    public async Task RangeAndFocusSurviveScrollingAwayAndBack()
    {
        var rows = new ObservableCollection<Row>();
        for (var i = 1; i <= 120; i++)
            rows.Add(new(i.ToString(), $"Бігун {i:000}"));
        var (window, table) = await app.OnUiAsync(() =>
        {
            var localization = app.Vm.Localization;
            var sheet = new SheetTable { Localization = localization, ItemsSource = rows };
            sheet.Bands = new SheetColumnBuilder(localization)
                .Text("Participants.Col.Number", nameof(Row.Number), width: 120)
                .Text("FinishRead.Col.FullName", nameof(Row.Name), width: 160)
                .Bands;
            var w = new Window { Width = 500, Height = 360, Content = sheet };
            w.Show();
            return (w, sheet);
        });
        try
        {
            await app.SettleAsync();
            await app.SettleAsync();

            // Click row 1 «№», Shift+click row 4 «ПІБ»: a 4×2 range, anchored on row 1 «№».
            var first = await app.OnUiAsync(() => CellCenter(window, rows[0], 0));
            var fourth = await app.OnUiAsync(() => CellCenter(window, rows[3], 1));
            await app.OnUiAsync(() => { window.MouseDown(first, MouseButton.Left); window.MouseUp(first, MouseButton.Left); });
            await app.SettleAsync();
            await app.OnUiAsync(() =>
            {
                window.MouseDown(fourth, MouseButton.Left, RawInputModifiers.Shift);
                window.MouseUp(fourth, MouseButton.Left, RawInputModifiers.Shift);
            });
            await app.SettleAsync();

            var before = await app.OnUiAsync(() => State(window, rows));
            output.WriteLine($"before: {before}");
            Assert.Equal(8, before.InRange);
            Assert.True(before.AnchorFocused, "the anchor cell has the focus before scrolling");

            var scroll = await app.OnUiAsync(() => BodyScroll(table));
            var rowHeight = await app.OnUiAsync(() => Cells(window).First(c => ReferenceEquals(c.DataContext, rows[0])).Bounds.Height);
            await app.OnUiAsync(() => scroll.Offset = new Vector(0, 3000));
            await app.SettleAsync();
            await app.SettleAsync();
            var away = await app.OnUiAsync(() => State(window, rows));
            output.WriteLine($"away: {away}");
            Assert.Equal(0, away.Realized);

            // Back so that the anchor row is only half on screen: handing it the focus must not scroll the body.
            var halfRow = Math.Round(rowHeight / 2);
            await app.OnUiAsync(() => scroll.Offset = new Vector(0, halfRow));
            await app.SettleAsync();
            await app.SettleAsync();
            var back = await app.OnUiAsync(() => State(window, rows));
            output.WriteLine($"back: {back}, row height {rowHeight}");
            Assert.Equal(8, back.Realized);
            Assert.Equal(8, back.InRange);
            Assert.True(back.AnchorFocused, "the anchor cell has the focus again after scrolling back");
            Assert.Equal(halfRow, await app.OnUiAsync(() => scroll.Offset.Y), precision: 1);
        }
        finally
        {
            await app.OnUiAsync(window.Close);
        }
    }

    private sealed record Snapshot(int Realized, int InRange, bool AnchorFocused, string Focused)
    {
        public override string ToString() => $"realized {Realized}, in range {InRange}, anchor focused {AnchorFocused}, focus {Focused}";
    }

    // The cells of rows 1–4 that are realized and carry the :range wash, and whether row 1 «№» holds the focus.
    private static Snapshot State(Window window, IList<Row> rows)
    {
        var wanted = rows.Take(4).ToHashSet();
        var cells = Cells(window).Where(c => c.DataContext is Row r && wanted.Contains(r)).ToList();
        var focused = TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement();
        var anchor = cells.FirstOrDefault(c => ReferenceEquals(c.DataContext, rows[0]) && ColumnIndex(c) == 0);
        var anchorFocused = anchor is not null && (ReferenceEquals(focused, anchor) || anchor.IsKeyboardFocusWithin);
        return new(cells.Count, cells.Count(c => c.Classes.Contains(":range")), anchorFocused,
            focused?.GetType().Name ?? "null");
    }

    private static IEnumerable<ContentControl> Cells(Visual root) =>
        root.GetVisualDescendants().OfType<ContentControl>()
            .Where(c => c.GetType().Name == "SheetCell" && c.IsEffectivelyVisible);

    private static int ColumnIndex(Control cell) => (int)cell.GetType().GetProperty("ColumnIndex")!.GetValue(cell)!;

    private static Point CellCenter(Window window, Row row, int column)
    {
        var cell = Cells(window).First(c => ReferenceEquals(c.DataContext, row) && ColumnIndex(c) == column);
        return cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), window)
               ?? throw new InvalidOperationException("cell not in the tree");
    }

    private static ScrollViewer BodyScroll(SheetTable table)
    {
        var field = typeof(SheetTable).GetField("_bodyScroll", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (ScrollViewer)field.GetValue(table)!;
    }
}
