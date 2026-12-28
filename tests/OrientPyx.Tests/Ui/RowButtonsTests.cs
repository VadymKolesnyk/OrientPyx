using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// The buttons and check boxes in a table's rows never make the row taller than a row of plain text, and the buttons are
/// square and fit their column.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class RowButtonsTests(HeadlessApp app)
{
    public sealed class Row
    {
        public string Name { get; set; } = "Рядок";
        public bool Flag { get; set; } = true;
    }

    [Fact]
    public async Task ButtonsAndCheckBoxesKeepTheRowAsLowAsText()
    {
        var plain = await MeasureAsync(b => b);
        var full = await MeasureAsync(b => b
            .Check("Col.Flag", nameof(Row.Flag), width: 70)
            .Custom("Col.Actions", () => RowButtons.Cell(RowButtons.Icon("Pencil"), RowButtons.Icon("Printer")),
                width: RowButtons.ColumnWidth(2))
            .DeleteAction(_ => { }, "Common.Delete"));

        Assert.True(plain.RowHeight > 0);
        Assert.Equal(plain.RowHeight, full.RowHeight);
        Assert.Equal(3, full.Buttons.Count);
        Assert.All(full.Buttons, b =>
        {
            Assert.Equal(b.Width, b.Height);
            Assert.True(b.Right <= b.CellWidth, $"the button ends at {b.Right} in a cell {b.CellWidth} px wide");
        });
    }

    private sealed record ButtonBox(double Width, double Height, double Right, double CellWidth);

    private async Task<(double RowHeight, List<ButtonBox> Buttons)> MeasureAsync(Func<SheetColumnBuilder, SheetColumnBuilder> add)
    {
        var (window, table) = await app.OnUiAsync(() =>
        {
            var localization = app.Vm.Localization;
            var sheet = new SheetTable { Localization = localization, ItemsSource = new ObservableCollection<Row> { new(), new() } };
            sheet.Bands = add(new SheetColumnBuilder(localization).Text("Col.Name", nameof(Row.Name), width: 100)).Bands;
            var shown = new Window { Width = 600, Height = 320, Content = sheet };
            shown.Show();
            return (shown, sheet);
        });
        try
        {
            await app.SettleAsync();
            await app.SettleAsync();
            return await app.OnUiAsync(() =>
            {
                var row = table.GetVisualDescendants().OfType<ListBoxItem>().First();
                var buttons = row.GetVisualDescendants().OfType<Button>().Where(b => b is not CheckBox).Select(b =>
                {
                    var cell = b.FindAncestorOfType<SheetCell>()!;
                    var right = b.TranslatePoint(new Point(b.Bounds.Width, 0), cell)!.Value.X;
                    return new ButtonBox(b.Bounds.Width, b.Bounds.Height, right, cell.Bounds.Width);
                }).ToList();
                return (row.Bounds.Height, buttons);
            });
        }
        finally
        {
            await app.OnUiAsync(window.Close);
        }
    }
}
