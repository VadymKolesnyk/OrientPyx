using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Operations;
using OrientPyx.BusinessLogic.Services.Text;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>What a file dropped onto the window holds (<see cref="ImportFileRecognizer"/>).</summary>
public enum ImportFileKind
{
    /// <summary>Nothing the program imports.</summary>
    Unknown,

    /// <summary>UOF XML or an IOF entry / start / result list.</summary>
    ParticipantsXml,

    /// <summary>IOF <c>CourseData</c>.</summary>
    Courses,

    /// <summary>IOF <c>ClassList</c>.</summary>
    Classes,

    /// <summary>IOF <c>OrganisationList</c>.</summary>
    Organisations,

    /// <summary>An IOF list the program does not import.</summary>
    UnsupportedXml,

    /// <summary>A CSV / Excel table with a column of names.</summary>
    ParticipantsTable,

    /// <summary>A CSV / Excel table in which no column of names was found.</summary>
    UnknownTable,

    /// <summary>A timing system's chip read-out file.</summary>
    Readout
}

/// <summary>
/// Tells what a file is by its content, never by its name: XML by the root element (<see cref="XmlImportPages"/>), a
/// workbook or a text table by its captions and values, a read-out file by its timing system's header.
/// </summary>
public sealed class ImportFileRecognizer(ICsvParser csv, ISpreadsheetParser spreadsheets, IReadoutParserSelector readouts)
{
    /// <summary>An .xlsx is a zip package; the table then goes to the spreadsheet parser.</summary>
    public static bool IsWorkbook(byte[] bytes) => bytes is [(byte)'P', (byte)'K', 3, 4, ..];

    public ImportFileKind Recognize(byte[] bytes)
    {
        if (IsWorkbook(bytes))
        {
            try
            {
                return KindOf(spreadsheets.Parse(bytes));
            }
            catch (SpreadsheetFormatException)
            {
                return ImportFileKind.Unknown; // a Word document, a plain zip
            }
        }

        var xml = XmlEncodingReader.DecodeXml(bytes);
        if (xml.AsSpan().TrimStart().StartsWith("<"))
            return XmlImportPages.Of(IofListReader.RootName(xml)) switch
            {
                XmlImportPage.Participants => ImportFileKind.ParticipantsXml,
                XmlImportPage.Courses => ImportFileKind.Courses,
                XmlImportPage.Classes => ImportFileKind.Classes,
                XmlImportPage.Organisations => ImportFileKind.Organisations,
                XmlImportPage.Unsupported => ImportFileKind.UnsupportedXml,
                _ => ImportFileKind.Unknown
            };

        var text = CsvEncodingReader.Decode(bytes);
        // A control character no text file has: an image, a PDF, a program.
        if (string.IsNullOrWhiteSpace(text) || text.Any(c => c < ' ' && c is not ('\t' or '\r' or '\n' or '\f')))
            return ImportFileKind.Unknown;
        return TextKind(text);
    }

    private ImportFileKind TextKind(string text)
    {
        // A header naming the card column settles it, though the file may have name columns too.
        var sportTime = readouts.For(ReadoutType.SportTime);
        var firstLine = text.AsSpan().TrimStart().ToString().Split('\n', 2)[0];
        if (readouts.For(ReadoutType.SportIdent).CanParse(text)
            || (firstLine.Contains("SI-Card", StringComparison.OrdinalIgnoreCase) && sportTime.CanParse(text)))
            return ImportFileKind.Readout;

        CsvParticipantData table;
        try
        {
            table = csv.Parse(text);
        }
        catch (CsvFormatException)
        {
            return ImportFileKind.Unknown;
        }
        var kind = KindOf(table);
        // A Sport Time file without its header is known only by digits in the card's place, so names go first.
        return kind == ImportFileKind.UnknownTable && sportTime.CanParse(text) ? ImportFileKind.Readout : kind;
    }

    private static ImportFileKind KindOf(CsvParticipantData table)
    {
        if (CsvParticipantMapper.HeaderMap(table.Header, ImportTarget.Builtins, []).ContainsKey(ImportTarget.FullName))
            return ImportFileKind.ParticipantsTable;
        // No caption names it: by the values, the first row included (the table may have no header).
        IReadOnlyList<IReadOnlyList<string>> rows = [table.Header, .. table.Rows];
        if (CsvContentGuesser.Guess(rows, table.Header.Count, ImportTarget.Builtins).ContainsKey(ImportTarget.FullName))
            return ImportFileKind.ParticipantsTable;
        // One column of anything is plain text, not a table.
        return table.Header.Count > 1 ? ImportFileKind.UnknownTable : ImportFileKind.Unknown;
    }
}
