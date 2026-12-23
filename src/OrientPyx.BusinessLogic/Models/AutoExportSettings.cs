namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// «Онлайн-результати → Автоекспорт» of this computer: the folder the IOF XML files are kept fresh in (for LiveResults Client,
/// WinSplits, a site sync), which files, how often, and an optional program run after a write. Per machine (app.db) —
/// every computer writes into its own folder; what goes into the files is the competition's
/// <see cref="IofExportSettings"/>.
/// </summary>
public sealed class AutoExportSettings
{
    public const int DefaultIntervalSeconds = 30;
    public const int MinIntervalSeconds = 5;
    public const int MaxIntervalSeconds = 3600;

    /// <summary>The written path in the command's arguments.</summary>
    public const string FilePlaceholder = "{file}";

    private const string ResultsFileName = "results.xml";
    private const string StartListFileName = "startlist.xml";

    /// <summary>The folder (an absolute path on this computer); blank = not chosen.</summary>
    public string Folder { get; set; } = string.Empty;

    /// <summary>Put before the fixed file names («cup_» → «cup_results.xml»); blank by default.</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>Write the day's ResultList (results with splits).</summary>
    public bool WriteResults { get; set; } = true;

    /// <summary>Write the day's StartList.</summary>
    public bool WriteStartList { get; set; } = true;

    public int IntervalSeconds { get; set; } = DefaultIntervalSeconds;

    /// <summary>Also write soon after every data change of the competition (the interval stays as the fallback).</summary>
    public bool OnChange { get; set; } = true;

    /// <summary>The program run after a write (no shell); blank = none.</summary>
    public string CommandPath { get; set; } = string.Empty;

    /// <summary>Its arguments, split like a command line (double quotes group); <see cref="FilePlaceholder"/> = the written file.</summary>
    public string CommandArguments { get; set; } = string.Empty;

    public bool HasCommand => CommandPath.Trim().Length > 0;

    /// <summary>The file name of a list: the prefix + «results.xml» / «startlist.xml».</summary>
    public string FileName(IofListKind kind) =>
        CleanPrefix(Prefix) + (kind == IofListKind.ResultList ? ResultsFileName : StartListFileName);

    /// <summary>A copy with trimmed text, a file-name-safe prefix and the interval in range.</summary>
    public AutoExportSettings Normalized() => new()
    {
        Folder = Folder.Trim(),
        Prefix = CleanPrefix(Prefix),
        WriteResults = WriteResults,
        WriteStartList = WriteStartList,
        IntervalSeconds = Math.Clamp(IntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds),
        OnChange = OnChange,
        CommandPath = CommandPath.Trim(),
        CommandArguments = CommandArguments.Trim(),
    };

    // The characters no file system takes in a name (the same set on every OS, so a prefix works on Windows and macOS).
    private static string CleanPrefix(string prefix) =>
        new(prefix.Trim().Where(c => !char.IsControl(c) && "\\/:*?\"<>|".IndexOf(c) < 0).ToArray());
}
