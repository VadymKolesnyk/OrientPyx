using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// The CUPS command-line tools — the print system of macOS (and most Linux desktops). Printers are the CUPS queues
/// (<c>lpstat</c>), a job is a file handed to <c>lp</c>. Every tool runs with <c>LC_ALL=C</c>: their messages are
/// localized (a Ukrainian macOS says «немає стандартного для системи місця призначення»), and the parsing reads the
/// English ones.
/// </summary>
internal static partial class CupsPrinting
{
    private const string Lp = "/usr/bin/lp";
    private const string Lpstat = "/usr/bin/lpstat";
    private const string Lpoptions = "/usr/bin/lpoptions";
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SubmitTimeout = TimeSpan.FromSeconds(30);

    private static readonly Lazy<bool> Available =
        new(() => !OperatingSystem.IsWindows() && File.Exists(Lp) && File.Exists(Lpstat));

    /// <summary>True where <c>lp</c> and <c>lpstat</c> exist (not on Windows, which prints through GDI).</summary>
    public static bool IsAvailable => Available.Value;

    /// <summary>The CUPS queues, the system default first; empty when there are none (or CUPS does not answer).</summary>
    public static IReadOnlyList<string> GetPrinters()
    {
        if (!IsAvailable)
            return [];
        var names = Run(Lpstat, ["-e"], QueryTimeout);
        var fallback = Run(Lpstat, ["-d"], QueryTimeout);
        return OrderPrinters(names.ExitCode == 0 ? names.Output : string.Empty, ParseDefault(fallback.Output));
    }

    /// <summary>What the queue accepts: raw bytes (no driver) or a document with a paper size.</summary>
    public static CupsQueue ReadQueue(string printer)
    {
        var options = Run(Lpoptions, ["-p", printer, "-l"], QueryTimeout);
        if (options.ExitCode != 0)
            return CupsQueue.Unknown;
        return CupsQueue.Parse(options.Output, TryReadPpd(printer));
    }

    /// <summary>
    /// Sends <paramref name="content"/> to <paramref name="printer"/> (the default destination when null) through a
    /// temporary file. Throws <see cref="InvalidOperationException"/> with <c>lp</c>'s own message when it refuses.
    /// </summary>
    public static void Submit(string? printer, byte[] content, string extension, string? media, bool raw,
        IReadOnlyList<string>? options = null)
    {
        var file = Path.Combine(Path.GetTempPath(), $"orientpyx-print-{Guid.NewGuid():N}{extension}");
        File.WriteAllBytes(file, content);
        try
        {
            var result = Run(Lp, BuildLpArguments(printer, file, media, raw, options), SubmitTimeout);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Output)
                    ? $"lp exited with code {result.ExitCode}."
                    : result.Output.Trim());
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
                // lp has already copied the file into the spool; a leftover temp file is harmless.
            }
        }
    }

    /// <summary>The <c>lp</c> arguments of one job. A raw job passes the bytes untouched (ESC/POS); a document is printed
    /// at 100 % on <paramref name="media"/> (the queue's default when null), with the driver
    /// <paramref name="options"/> (<c>Keyword=Choice</c>, e.g. <see cref="CupsQueue.CutOptions"/>).</summary>
    public static IReadOnlyList<string> BuildLpArguments(string? printer, string file, string? media, bool raw,
        IReadOnlyList<string>? options = null)
    {
        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(printer))
            args.AddRange(["-d", printer]);
        args.AddRange(["-t", "OrientPyx"]);
        if (raw)
        {
            args.AddRange(["-o", "raw"]);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(media))
                args.AddRange(["-o", "media=" + media]);
            args.AddRange(["-o", "print-scaling=none"]);
            foreach (var option in options ?? [])
                args.AddRange(["-o", option]);
        }
        args.Add("--");
        args.Add(file);
        return args;
    }

    /// <summary>Queue names from <c>lpstat -e</c> (one per line), <paramref name="defaultPrinter"/> moved first.</summary>
    public static IReadOnlyList<string> OrderPrinters(string lpstatE, string? defaultPrinter)
    {
        var names = lpstatE.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (defaultPrinter is not null && names.Remove(defaultPrinter))
            names.Insert(0, defaultPrinter);
        return names;
    }

    /// <summary>The queue in «system default destination: NAME» (C locale), else null.</summary>
    public static string? ParseDefault(string lpstatD)
    {
        var match = DefaultLine().Match(lpstatD);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    // The PPD of a driver queue (world-readable on macOS: /etc/cups/ppd is 755, the files 644). Null when it can't be read.
    private static string? TryReadPpd(string printer)
    {
        if (printer.IndexOfAny(['/', '\\', '\0']) >= 0 || printer.Contains(".."))
            return null;
        try
        {
            var path = Path.Combine("/etc/cups/ppd", printer + ".ppd");
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (int ExitCode, string Output) Run(string exe, IReadOnlyList<string> args, TimeSpan timeout)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        info.Environment["LC_ALL"] = "C";
        info.Environment["LANG"] = "C";

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{exe} did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }
            throw new TimeoutException($"{Path.GetFileName(exe)} did not answer in {timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
        }
        Task.WaitAll(stdout, stderr);
        var output = stdout.Result;
        if (stderr.Result.Length > 0)
            output = output.Length > 0 ? output + "\n" + stderr.Result : stderr.Result;
        return (process.ExitCode, output);
    }

    [GeneratedRegex(@"system default destination:\s*(\S+)")]
    private static partial Regex DefaultLine();
}

/// <summary>A paper the driver lists, in millimetres.</summary>
internal readonly record struct CupsPaper(string Name, float WidthMm, float HeightMm);

/// <summary>
/// What a CUPS queue takes, read from <c>lpoptions -l</c> (its PPD's options, answered by the scheduler) and, when
/// readable, the PPD itself (paper dimensions). A queue with no options at all is a raw queue — no driver — so it gets
/// printer language (ESC/POS) bytes instead of a document.
/// </summary>
internal sealed partial record CupsQueue(bool IsRaw, bool AcceptsCustomSize, IReadOnlyList<CupsPaper> Papers)
{
    /// <summary>Nothing known (the queue did not answer): print a document and let CUPS choose.</summary>
    public static CupsQueue Unknown { get; } = new(false, true, []);

    /// <summary>
    /// <c>Keyword=Choice</c> options that make the driver cut the strip after the slip, for a driver whose cut option
    /// is set to «no cut» (empty when it already cuts or has no such option). Thermal drivers name it differently —
    /// Epson <c>TmxPaperCut</c> (NoCut / CutPerJob / CutPerPage), Star <c>DocCutType</c> (0NoCutDoc / 1PartialCutDoc /
    /// 2FullCutDoc), others <c>CutType</c>, <c>CutMode</c>, <c>PaperCut</c>… — so any option with «cut» in its keyword
    /// counts; a per-page one is left alone when a per-document one exists (a long slip may be paged).
    /// </summary>
    public IReadOnlyList<string> CutOptions { get; init; } = [];

    public static CupsQueue Parse(string lpoptionsOutput, string? ppd)
    {
        var lines = lpoptionsOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
            return new CupsQueue(true, false, []);
        return ParseSizes(lines, ppd) with { CutOptions = ChooseCutOptions(lines) };
    }

    private static CupsQueue ParseSizes(string[] lines, string? ppd)
    {
        var sizes = lines.FirstOrDefault(l => l.StartsWith("PageSize/", StringComparison.Ordinal) || l.StartsWith("PageSize:", StringComparison.Ordinal))
            ?? lines.FirstOrDefault(l => l.StartsWith("media/", StringComparison.Ordinal) || l.StartsWith("media:", StringComparison.Ordinal));
        if (sizes is null)
            return new CupsQueue(false, true, []);

        var tokens = sizes[(sizes.IndexOf(':') + 1)..]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.TrimStart('*'))
            .ToList();
        var custom = tokens.Any(t => t.StartsWith("Custom.", StringComparison.OrdinalIgnoreCase))
                     || (ppd?.Contains("*CustomPageSize True", StringComparison.Ordinal) ?? false);

        var papers = ppd is null ? [] : PpdPapers(ppd);
        if (papers.Count == 0)
            papers = tokens.Select(PaperFromName).OfType<CupsPaper>().ToList();
        return new CupsQueue(false, custom, papers);
    }

    // «Keyword/Text: Choice *Default Choice» lines whose keyword mentions cutting (not «…Cutter…» = installed hardware).
    private static List<string> ChooseCutOptions(string[] lines)
    {
        var cutLines = lines
            .Select(l => (Keyword: l[..Math.Max(0, l.IndexOfAny(['/', ':']))], Line: l))
            .Where(o => o.Keyword.Contains("cut", StringComparison.OrdinalIgnoreCase)
                        && !o.Keyword.Contains("cutter", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var hasDocumentCut = cutLines.Any(o => !IsPageOption(o.Keyword));
        var result = new List<string>();
        foreach (var (keyword, line) in cutLines)
        {
            if (hasDocumentCut && IsPageOption(keyword))
                continue;
            var choices = line[(line.IndexOf(':') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var current = choices.FirstOrDefault(c => c.StartsWith('*'))?.TrimStart('*');
            if (current is null || !IsNoCut(current))
                continue; // the driver already cuts (or its default is unknown) — leave the user's setting
            var best = choices.Select(c => c.TrimStart('*')).Where(c => !IsNoCut(c))
                .OrderBy(CutRank).FirstOrDefault();
            if (best is not null)
                result.Add(keyword + "=" + best);
        }
        return result;

        static bool IsPageOption(string keyword) => keyword.Contains("page", StringComparison.OrdinalIgnoreCase);
    }

    // «NoCut», «0NoCutDoc», «None», «Off», «False», «Never», «Disable(d)», «0».
    private static bool IsNoCut(string choice) => NoCutChoice().IsMatch(choice);

    // Per document / job first, then a partial cut, then anything else that cuts.
    private static int CutRank(string choice) =>
        choice.Contains("job", StringComparison.OrdinalIgnoreCase) || choice.Contains("doc", StringComparison.OrdinalIgnoreCase) ? 0
        : choice.Contains("partial", StringComparison.OrdinalIgnoreCase) ? 1
        : choice.Contains("page", StringComparison.OrdinalIgnoreCase) ? 3
        : 2;

    [GeneratedRegex(@"(?i)^(\d*no.?cut.*|none|off|false|no|never|disabled?|0)$")]
    private static partial Regex NoCutChoice();

    // *PaperDimension Name/Text: "width height" (points).
    private static List<CupsPaper> PpdPapers(string ppd)
    {
        var papers = new List<CupsPaper>();
        foreach (Match m in PaperDimension().Matches(ppd))
        {
            if (float.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                && float.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
                papers.Add(new CupsPaper(m.Groups[1].Value, w / 72f * 25.4f, h / 72f * 25.4f));
        }
        return papers;
    }

    // A size spelled in its name: "80x297mm", "X80MMY3276MM", "w227h841" (points, as CUPS names custom IPP sizes).
    private static CupsPaper? PaperFromName(string name)
    {
        var mm = MillimetreName().Match(name);
        if (mm.Success)
            return new CupsPaper(name, Parse(mm.Groups[1].Value), Parse(mm.Groups[2].Value));
        var pt = PointName().Match(name);
        if (pt.Success)
            return new CupsPaper(name, Parse(pt.Groups[1].Value) / 72f * 25.4f, Parse(pt.Groups[2].Value) / 72f * 25.4f);
        return null;

        static float Parse(string s) => float.Parse(s, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^\*PaperDimension\s+([^/:\s]+)[^:]*:\s*""\s*([\d.]+)\s+([\d.]+)\s*""", RegexOptions.Multiline)]
    private static partial Regex PaperDimension();

    [GeneratedRegex(@"(?i)^x?(\d+(?:\.\d+)?)\s*(?:mm)?\s*[xy]\s*(\d+(?:\.\d+)?)\s*mm$")]
    private static partial Regex MillimetreName();

    [GeneratedRegex(@"^w(\d+(?:\.\d+)?)h(\d+(?:\.\d+)?)$")]
    private static partial Regex PointName();
}

/// <summary>
/// The paper of a roll job on a driver queue. A driver that accepts any size gets the slip's own length
/// (<c>Custom.WxHmm</c>: the strip ends right after the text, as the Windows drivers do). One that does not gets its
/// longest roll paper of the right width — narrow and at least three times taller than wide, like
/// <c>RollPaper</c> on Windows — and the PDF page is that paper (no scaling; a longer printout is paged onto several);
/// the driver feeds to the last printed line. With neither, the queue's default paper and the slip's length.
/// </summary>
internal static class CupsRollPaper
{
    private const float MaxRollWidthMm = 90f;

    public static (string? Media, float PageHeightMm) Choose(CupsQueue queue, int widthMm, float contentHeightMm)
    {
        var height = MathF.Ceiling(contentHeightMm);
        if (queue.AcceptsCustomSize)
            return (FormattableString.Invariant($"Custom.{widthMm}x{height}mm"), height);

        CupsPaper? best = null;
        foreach (var p in queue.Papers)
        {
            if (p.WidthMm <= 0 || p.WidthMm > MaxRollWidthMm || p.HeightMm < 3 * p.WidthMm)
                continue;
            if (best is null
                || p.HeightMm > best.Value.HeightMm
                || (MathF.Abs(p.HeightMm - best.Value.HeightMm) < 0.5f && MathF.Abs(p.WidthMm - widthMm) < MathF.Abs(best.Value.WidthMm - widthMm)))
                best = p;
        }
        return best is { } roll ? (roll.Name, roll.HeightMm) : (null, height);
    }
}
