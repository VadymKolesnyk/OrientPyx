namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// The save dialog of the built-in «OrientPyx Print to PDF» printer (macOS / Linux) — the counterpart of the file
/// prompt Windows' «Microsoft Print to PDF» shows. Implemented by Presentation (it owns the window); the print services
/// in DataAccess ask it where to write the PDF.
/// </summary>
public interface IPrintToPdfPrompt
{
    /// <summary>The path chosen for the PDF, or null when the user cancelled. Callable from any thread.</summary>
    Task<string?> AskPathAsync(PrintToPdfKind kind, CancellationToken cancellationToken = default);
}

/// <summary>What is being saved — picks the suggested file name.</summary>
public enum PrintToPdfKind
{
    SplitPrintout,
    Winners,
    Statement
}
