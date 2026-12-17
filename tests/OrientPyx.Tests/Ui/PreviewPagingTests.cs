using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Presentation.Views.Pages;
using OrientPyx.Tests.Support;
using Xunit;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// The protocol preview's A4 pages (<see cref="PreviewPager"/>, <see cref="PreviewSheet"/>): a page holds the rows a Word
/// page of the .docx holds, and a header of another height above the table only moves the breaks — the table is not built
/// again (a few hundred rows cost about a second).
/// </summary>
[Collection(AppCollection.Name)]
public sealed class PreviewPagingTests(HeadlessApp app)
{
    private sealed class Host : IProtocolPreviewHost
    {
        public ProtocolPreviewViewModel Preview { get; } = new();

        public void MoveColumnByKey(string draggedKey, string targetKey, bool insertAfter) { }
    }

    [Fact]
    public async Task APage_HoldsTheRowsOfAWordPage_AndAHeaderOnlyMovesTheBreaks()
    {
        await app.OnUiAsync(() =>
        {
            var host = new Host();
            string[] captions = ["Місце", "Номер", "Прізвище, ім'я", "Рік", "Регіон", "Результат", "Очки"];
            for (var c = 0; c < captions.Length; c++)
                host.Preview.Columns.Add(new ProtocolPreviewColumn(c.ToString(), captions[c], "", c is 2 or 4, c == 2 ? 1 : 2));
            var rows = Enumerable.Range(1, 100).Select(i => new ProtocolPreviewRow(
                [i.ToString(), (100 + i).ToString(), "Прізвищенко Ім'я " + i, "2001", "Київська", "0:45:12", "95.50"], false)).ToList();
            host.Preview.Sections.Add(new ProtocolPreviewSection("Ч21Е", "5.2 км  18 КП", rows));

            var header = new TextBlock { Text = "", FontSize = PreviewSheet.LineFontSize };
            var grid = new Grid();
            var sheet = new Border
            {
                Width = PreviewSheet.ShortSide,
                Padding = PreviewSheet.Padding,
                BorderThickness = new Thickness(PreviewSheet.Border),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
                Child = new StackPanel { Children = { header, grid } }
            };
            var window = new Window { Width = 900, Height = 900, Content = new ScrollViewer { Content = new Border { Padding = new Thickness(24), Child = sheet } } };
            window.Show();
            new ProtocolPreviewTable(grid).Bind(host);
            Settle(window);

            // The .docx page: 769.9 pt inside the margins; a caption and the course line 12.65 + 2 pt each, the header row
            // 12.65 pt and its rule, then 12.65 pt a row — 57 rows.
            Assert.InRange(FirstPageRows(grid), 56, 58);
            var page1 = FirstPageRows(grid);
            var cell = grid.Children.OfType<TextBlock>().First(t => t.Text == "Прізвищенко Ім'я 1");

            // Three header lines above the table: page 1 holds fewer rows; the cells are the same controls.
            header.Text = "Організатор\nЗмагання\nПротокол";
            Settle(window);
            Assert.InRange(FirstPageRows(grid), page1 - 4, page1 - 2);
            Assert.Contains(cell, grid.Children);
            window.Close();
        });
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    // The body rows above the first page break (the first column's cells of the table).
    private static int FirstPageRows(Grid grid)
    {
        var firstBreak = grid.Children.OfType<StackPanel>().Min(p => p.Bounds.Top);
        return grid.Children.OfType<TextBlock>()
            .Count(t => t.DataContext is ProtocolPreviewColumn { Key: "0" } && t.Bounds.Top < firstBreak);
    }
}
