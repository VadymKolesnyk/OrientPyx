using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// A resting editable cell draws its text itself (no TextBlock child — one control less in every cell a scroll builds)
/// and must look exactly like the TextBlock it replaced. A read-only column is still that TextBlock (padding 10,0,
/// centred, trimmed with «…»), so the same value in both columns gives the same pixels — plain, trimmed and dimmed.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SheetTextCellTests(HeadlessApp app)
{
    public sealed class Row(string value, bool bright)
    {
        public string Value { get; set; } = value;
        public bool Bright { get; } = bright;
    }

    [Fact]
    public async Task ARestingCellDrawsItsTextAsATextBlockWould()
    {
        var rows = new ObservableCollection<Row>
        {
            new("Ґанджа Ївга", true),
            new("Довгий текст, що не влазить у колонку", true),
            new("Qwerty jgy 123", false),
        };
        var window = await app.OnUiAsync(() =>
        {
            var localization = app.Vm.Localization;
            var sheet = new SheetTable { Localization = localization, ItemsSource = rows };
            sheet.Bands = new SheetColumnBuilder(localization)
                .Text("FinishRead.Col.FullName", nameof(Row.Value), nameof(Row.Value), width: 140, opacityPath: nameof(Row.Bright))
                .Text("Participants.Col.Note", nameof(Row.Value), width: 140, opacityPath: nameof(Row.Bright))
                .Bands;
            var w = new Window { Width = 500, Height = 260, Content = sheet };
            w.Show();
            return w;
        });
        try
        {
            await app.SettleAsync();
            await app.SettleAsync();
            var report = await app.OnUiAsync(() =>
            {
                var lines = new List<string>();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                using var frame = window.CaptureRenderedFrame()
                                  ?? throw new InvalidOperationException("The headless window produced no frame.");
                using var buffer = frame.Lock();
                foreach (var (editable, readOnly) in RowsOfCells(window))
                {
                    var text = CellLabels.Of(editable).Single().Text;
                    Assert.Empty(editable.GetVisualDescendants().OfType<TextBlock>());
                    Assert.Equal(text, CellLabels.Of(readOnly).Single().Text);

                    var a = BoundsIn(window, editable);
                    var b = BoundsIn(window, readOnly);
                    Assert.Equal(a.Size, b.Size);
                    // The cell's inside, short of its gridline and of a row frame.
                    var differing = 0;
                    for (var y = 2; y < a.Height - 2; y++)
                        for (var x = 2; x < a.Width - 3; x++)
                            if (Sample(buffer, a.X + x, a.Y + y) != Sample(buffer, b.X + x, b.Y + y))
                                differing++;
                    if (differing > 0)
                        lines.Add($"«{text}»: {differing} pixels differ");
                }
                return lines;
            });
            Assert.True(report.Count == 0, string.Join("; ", report));
        }
        finally
        {
            await app.OnUiAsync(window.Close);
        }
    }

    // Each row's two cells (editable, read-only), top to bottom.
    private static List<(Control Editable, Control ReadOnly)> RowsOfCells(Window window)
        => window.GetVisualDescendants().OfType<Control>()
            .Where(c => c.GetType().Name == "SheetCell")
            .Select(c => (Cell: c, Bounds: BoundsIn(window, c)))
            .GroupBy(c => Math.Round(c.Bounds.Y))
            .OrderBy(g => g.Key)
            .Select(g => g.OrderBy(c => c.Bounds.X).Select(c => c.Cell).ToList())
            .Select(cells => (cells[0], cells[1]))
            .ToList();

    private static Rect BoundsIn(Visual root, Visual cell)
    {
        var origin = cell.TranslatePoint(new Point(0, 0), root) ?? default;
        return new Rect(origin, cell.Bounds.Size);
    }

    // One pixel of the frame, as its raw 32-bit value (both cells come from the same frame).
    private static int Sample(Avalonia.Platform.ILockedFramebuffer buffer, double x, double y)
        => Marshal.ReadInt32(buffer.Address, (int)Math.Floor(y) * buffer.RowBytes + (int)Math.Floor(x) * 4);
}
