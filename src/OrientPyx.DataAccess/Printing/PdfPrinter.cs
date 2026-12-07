using OrientPyx.BusinessLogic.Interfaces;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// «OrientPyx Print to PDF» — a printer of our own in the printer lists on macOS / Linux, where the system has no PDF
/// printer (its «PDF» is a button of the print dialog, which the app does not show). Choosing it asks where to save
/// (<see cref="IPrintToPdfPrompt"/>) and writes the PDF the CUPS job would print: a roll slip as one page of its own
/// length, the statement as A4 pages. A CUPS queue name has no spaces, so it never clashes with a real queue.
/// </summary>
internal static class PdfPrinter
{
    public const string Name = "OrientPyx Print to PDF";

    public static bool Is(string? printerName) => string.Equals(printerName, Name, StringComparison.Ordinal);

    /// <summary>Asks for the file, then builds and writes the PDF off the caller's thread; nothing when cancelled.</summary>
    public static async Task SaveAsync(IPrintToPdfPrompt prompt, PrintToPdfKind kind, Func<byte[]> buildPdf,
        CancellationToken cancellationToken)
    {
        var path = await prompt.AskPathAsync(kind, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
            return;
        await Task.Run(() => File.WriteAllBytes(path, buildPdf()), cancellationToken).ConfigureAwait(false);
    }
}
