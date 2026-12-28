using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// The sheet header: its sort buttons never take the keyboard focus, so Tab can't walk through them and scroll the
/// header (slaved to the body's horizontal offset) away from its columns; and a narrow header clips its name instead
/// of spending the few letters that fit on «…».
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SheetHeaderTests(HeadlessApp app)
{
    private const string LongHeader = "Стартовий час учасника на дистанції";

    public sealed class Row(string name)
    {
        public string Name { get; } = name;
    }

    [Fact]
    public async Task TabAfterASortClickAndABringIntoViewKeepTheHeaderInLineWithTheBody()
    {
        var rows = new ObservableCollection<Row>(Enumerable.Range(1, 40).Select(i => new Row($"Рядок {i}")));
        var (window, table, _) = await ShowTableAsync(rows, ["FinishRead.Col.FullName", "Col.B", "Col.C", "Col.D", "Col.E", "Col.F"], 220);
        try
        {
            var (body, header) = await app.OnUiAsync(() => (Scroll(table, "_bodyScroll"), Scroll(table, "_headerScroll")));
            var buttons = await app.OnUiAsync(() => SortButtons(table));
            Assert.Equal(6, buttons.Count);
            Assert.Equal(0, await app.OnUiAsync(() => buttons.Count(b => b.Focusable)));

            // A click on the second column's sort button, then Tab: it used to step from sort button to sort button,
            // the header's ScrollViewer bringing each into view while the body stayed where it was.
            var point = await app.OnUiAsync(() =>
                buttons[1].TranslatePoint(new Point(buttons[1].Bounds.Width / 2, buttons[1].Bounds.Height / 2), window)!.Value);
            await app.OnUiAsync(() => window.MouseDown(point, MouseButton.Left));
            await app.OnUiAsync(() => window.MouseUp(point, MouseButton.Left));
            await app.SettleAsync();
            for (var i = 0; i < 8; i++)
            {
                await app.OnUiAsync(() => window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null));
                await app.SettleAsync();
                var (bodyX, headerX, inHeader) = await app.OnUiAsync(() =>
                {
                    var focused = TopLevel.GetTopLevel(table)!.FocusManager!.GetFocusedElement() as Visual;
                    return (body.Offset.X, header.Offset.X, focused is not null && header.IsVisualAncestorOf(focused));
                });
                Assert.False(inHeader, $"Tab {i + 1} put the focus into the header");
                Assert.Equal(bodyX, headerX, precision: 3);
            }

            // Nothing inside the header scrolls it on its own, not even an explicit bring-into-view of a column past
            // the right edge.
            await app.OnUiAsync(() => Labels(table).Last().BringIntoView());
            await app.SettleAsync();
            var (bx, hx) = await app.OnUiAsync(() => (body.Offset.X, header.Offset.X));
            Assert.Equal(bx, hx, precision: 3);
        }
        finally
        {
            await app.OnUiAsync(window.Close);
        }
    }

    [Fact]
    public async Task ANarrowHeaderClipsItsNameAndAWideOneEndsItWithAnEllipsis()
    {
        var rows = new ObservableCollection<Row>(Enumerable.Range(1, 5).Select(i => new Row($"Рядок {i}")));
        var (window, table, columns) = await ShowTableAsync(rows, [LongHeader], 220);
        try
        {
            var label = await app.OnUiAsync(() => Labels(table).Single(l => l.Text == LongHeader));
            Assert.Equal(TextTrimming.CharacterEllipsis, await app.OnUiAsync(() => label.TextTrimming));

            await app.OnUiAsync(() => columns[0].Width = 70);
            await app.SettleAsync();
            var (trimming, clipped, width) = await app.OnUiAsync(() => (label.TextTrimming, label.ClipToBounds, label.Bounds.Width));
            Assert.Equal(TextTrimming.None, trimming);
            Assert.True(clipped, "a clipped name must not run into the sort button");
            Assert.True(width < 60, $"the label is {width} px wide in a 70 px column");

            await app.OnUiAsync(() => columns[0].Width = 220);
            await app.SettleAsync();
            Assert.Equal(TextTrimming.CharacterEllipsis, await app.OnUiAsync(() => label.TextTrimming));
        }
        finally
        {
            await app.OnUiAsync(window.Close);
        }
    }

    [Fact]
    public async Task DraggingAColumnEdgeFollowsThePointerWhenTheLayoutLagsBehind()
    {
        var rows = new ObservableCollection<Row>(Enumerable.Range(1, 5).Select(i => new Row($"Рядок {i}")));
        var (window, table, columns) = await ShowTableAsync(rows, ["FinishRead.Col.FullName", "Col.B"], 90);
        try
        {
            var widths = await app.OnUiAsync(() =>
            {
                var grip = table.GetVisualDescendants().OfType<Thumb>().First(t => t.Classes.Contains("rosterResize"));
                Assert.Contains(grip.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>(), r => r.Name == "grip" && r.Bounds.Height > 0);
                var start = grip.TranslatePoint(new Point(4, 5), window)!.Value;
                var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
                var held = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
                grip.RaiseEvent(new PointerPressedEventArgs(grip, pointer, window, start, 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));

                // Ten moves of 5 px in one go: no layout pass comes between them, so the grip itself stays where it was.
                var seen = new List<double>();
                for (var i = 1; i <= 10; i++)
                {
                    grip.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, grip, pointer, window,
                        start + new Point(5 * i, 0), (ulong)i, held, KeyModifiers.None));
                    seen.Add(columns[0].Width);
                }
                grip.RaiseEvent(new PointerReleasedEventArgs(grip, pointer, window, start + new Point(50, 0), 11,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
                return seen;
            });

            Assert.Equal(Enumerable.Range(1, 10).Select(i => 90.0 + 5 * i), widths.Select(w => Math.Round(w, 3)));
        }
        finally
        {
            await app.OnUiAsync(window.Close);
        }
    }

    private async Task<(Window Window, SheetTable Table, IReadOnlyList<SheetColumn> Columns)> ShowTableAsync(
        ObservableCollection<Row> rows, string[] headerKeys, double width)
    {
        var shown = await app.OnUiAsync(() =>
        {
            var localization = app.Vm.Localization;
            var table = new SheetTable { Localization = localization, ItemsSource = rows };
            var builder = new SheetColumnBuilder(localization);
            foreach (var key in headerKeys)
                builder.Text(key, nameof(Row.Name), width: width);
            table.Bands = builder.Bands;
            var window = new Window { Width = 600, Height = 320, Content = table };
            window.Show();
            return (window, table, (IReadOnlyList<SheetColumn>)builder.Bands.SelectMany(b => b.Columns).ToList());
        });
        await app.SettleAsync();
        await app.SettleAsync();
        return shown;
    }

    private static List<Button> SortButtons(SheetTable table) =>
        table.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("rosterSort")).ToList();

    private static List<TextBlock> Labels(SheetTable table) =>
        table.GetVisualDescendants().OfType<TextBlock>().Where(t => t.GetType().Name == "SheetHeaderLabel").ToList();

    private static ScrollViewer Scroll(SheetTable table, string field) =>
        (ScrollViewer)typeof(SheetTable).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(table)!;
}
