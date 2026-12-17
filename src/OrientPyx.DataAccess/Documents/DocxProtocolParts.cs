using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Wordprocessing;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Documents;

/// <summary>
/// Pieces both .docx protocol writers share: the officials' signature block every protocol ends with, and «keep with
/// next» (a group caption and the table header stay on the page of the group's first row — the preview pages the
/// document the same way).
/// </summary>
internal static class DocxProtocolParts
{
    // The officials' block geometry (twips; the preview's OfficialsBlock mirrors it): set 1 cm in from the margin, at
    // most 18 cm wide — the role, then the name — one line a row.
    private const int OfficialsIndent = 567;
    private const int OfficialsMaxWidth = 10206;

    /// <summary>The share of the block's width of each of its two columns: role, name.</summary>
    internal static readonly double[] OfficialsColumns = [0.4, 0.6];

    /// <summary>Appends the officials' block (nothing when there are none): a border-less indented table, one line per
    /// official — the role, the name (with the judge category).</summary>
    public static void AppendOfficials(Body body, IReadOnlyList<ProtocolOfficial> officials, int printableWidthTwips)
    {
        if (officials.Count == 0)
            return;

        // A little breathing room above the block; it stays with the block.
        body.Append(new Paragraph(new ParagraphProperties(new KeepNext())));

        var width = Math.Min(printableWidthTwips - OfficialsIndent, OfficialsMaxWidth);
        var widths = OfficialsColumns.Select(f => (int)(width * f)).ToArray();
        widths[^1] = width - widths[..^1].Sum();

        var none = new TableBorders(
            new TopBorder { Val = BorderValues.None },
            new LeftBorder { Val = BorderValues.None },
            new BottomBorder { Val = BorderValues.None },
            new RightBorder { Val = BorderValues.None },
            new InsideHorizontalBorder { Val = BorderValues.None },
            new InsideVerticalBorder { Val = BorderValues.None });
        var table = new Table(new TableProperties(
            new TableWidth { Width = width.ToString(), Type = TableWidthUnitValues.Dxa },
            new TableIndentation { Width = OfficialsIndent, Type = TableWidthUnitValues.Dxa },
            none,
            new TableLayout { Type = TableLayoutValues.Fixed }));
        var grid = new TableGrid();
        foreach (var w in widths)
            grid.Append(new GridColumn { Width = w.ToString() });
        table.Append(grid);

        for (var i = 0; i < officials.Count; i++)
        {
            var last = i == officials.Count - 1;
            var row = new TableRow(new TableRowProperties(new CantSplit()));
            row.Append(
                OfficialCell(officials[i].Role, widths[0], keepNext: !last),
                OfficialCell(officials[i].NameWithCategory, widths[1], keepNext: !last));
            table.Append(row);
        }
        body.Append(table);
    }

    // One cell of the block.
    private static TableCell OfficialCell(string text, int widthTwips, bool keepNext)
    {
        var props = new TableCellProperties(new TableCellWidth { Width = widthTwips.ToString(), Type = TableWidthUnitValues.Dxa });

        var paragraph = new Paragraph(new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
        if (keepNext)
            paragraph.ParagraphProperties = new ParagraphProperties(new KeepNext());
        return new TableCell(props, paragraph);
    }

    /// <summary>Marks every paragraph of an element (a caption paragraph, a table row) «keep with next», so Word never
    /// leaves it alone at the bottom of a page.</summary>
    public static T KeepWithNext<T>(T element) where T : OpenXmlElement
    {
        IEnumerable<Paragraph> paragraphs = element is Paragraph own ? [own] : element.Descendants<Paragraph>();
        foreach (var paragraph in paragraphs.ToList())
        {
            var props = paragraph.ParagraphProperties ??= new ParagraphProperties();
            if (props.KeepNext is null)
                props.PrependChild(new KeepNext()); // first child: CT_PPrBase order (no pStyle here)
        }
        return element;
    }
}
