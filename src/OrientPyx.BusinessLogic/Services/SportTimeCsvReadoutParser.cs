using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// <see cref="IReadoutParser"/> for the <b>Sport Time</b> timing-system CSV export: a semicolon-separated
/// file with a named header, matched by column name. It differs from the SPORTident export in several ways
/// this parser handles:
/// <list type="bullet">
///   <item>Columns are named <c>SI-Card</c> (chip), <c>read at</c> (the read moment — a <b>time only</b>,
///   no date), <c>start time</c>, <c>Finish time</c>, and after <c>No. of punches</c> a tail of
///   <c>N.CN;N.DOW;N.Time</c> punch triplets.</item>
///   <item>The dedicated <c>*_DOW</c> columns are always empty; instead the weekday, when present, is written
///   in parentheses after the time itself — e.g. <c>11:17:16.187 (Вт)</c> — using Ukrainian codes, and it
///   may be absent entirely.</item>
///   <item>The file has no date at all, so timestamps are placed on a synthetic base date (anchored to the
///   finish's weekday when known); only time differences matter downstream, and midnight crossings are kept
///   correct by the weekday-in-parentheses plus the monotonic fallback (see <see cref="ReadoutTimeResolver"/>).</item>
///   <item>A wholly-empty punch triplet is a MISSED punch (reader-station glitch) — skipped, not treated as
///   the end of the list — so later punches are still read.</item>
///   <item>Sport Time sometimes exports the <b>same layout with no header row</b> (the first line is already
///   a data row). We detect that — the SI-Card position holds a number, not the column name — and fall back
///   to the fixed column positions of this format, reading every line as data.</item>
/// </list>
/// The bytes are windows-1251 in practice; decoding to text is the caller's job (this parses text only).
/// </summary>
public sealed class SportTimeCsvReadoutParser : IReadoutParser
{
    private const char Delimiter = ';';
    private const string SourceFormat = "SportTime-CSV";

    private const string ChipColumn = "SI-Card";
    private const string ReadAtColumn = "read at";
    private const string StartTimeColumn = "start time";
    private const string FinishTimeColumn = "Finish time";
    private const string PunchCountColumn = "No. of punches";

    // The fixed column positions of the Sport Time export, used when the file carries NO header row (the
    // reader occasionally omits it). They match the named layout exactly:
    //   No.;read at;SI-Card;St no;cat.;…;start time;FI_CN;FI_DOW;Finish time;No. of punches;1.CN;1.DOW;1.Time;…
    // so "No. of punches" is at index 28 and the first punch triplet begins at 29.
    private static readonly ColumnLayout HeaderlessLayout = new(
        Chip: 2, ReadAt: 1, Start: 24, Finish: 27, FirstPunch: 29);

    // A synthetic base date the file itself doesn't carry. Its weekday is shifted to match the finish's
    // parenthesised DOW when there is one, so weekday-relative dating works; otherwise it's arbitrary and
    // only the monotonic fallback orders the course. Absolute dates are meaningless here — only diffs are.
    //
    // The offset, however, is NOT meaningless: every consumer renders these stamps with ToLocalTime(), so a
    // UTC-zero offset would shift the displayed time of day by the local UTC offset (e.g. 11:17 read as
    // 14:17 at UTC+3). The base therefore carries the LOCAL offset, so a bare "11:17:16" in the file stays
    // 11:17:16 on screen.
    private static DateTimeOffset SyntheticBase
    {
        get
        {
            var date = new DateTime(2001, 1, 1); // 2001-01-01 is a Monday.
            return new DateTimeOffset(date, TimeZoneInfo.Local.GetUtcOffset(date));
        }
    }

    public bool CanParse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;

        var firstLine = FirstLine(content);
        if (firstLine is null)
            return false;

        var fields = SplitLine(firstLine);
        // A real Sport Time readout either names the SI-Card column in its header, or — when the reader
        // omitted the header — begins straight with a data row whose fixed SI-Card position holds a chip
        // number. Accept both.
        return IndexOf(fields, ChipColumn) >= 0 || IsHeaderlessDataRow(fields);
    }

    // True when the first line is a Sport Time DATA row rather than a header: the chip-number position holds
    // an all-digit value. A header row has the text "SI-Card" there instead, so this cleanly tells them apart.
    private static bool IsHeaderlessDataRow(IReadOnlyList<string> fields)
    {
        var chip = Field(fields, HeaderlessLayout.Chip).Trim();
        return chip.Length > 0 && chip.All(char.IsDigit);
    }

    public ChipReadData Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ReadoutFormatException("The file is empty.");

        var text = content.TrimStart('﻿');
        var lines = text.Split('\n');
        if (lines.Length == 0)
            throw new ReadoutFormatException("The file has no rows.");

        // The header (or, headerless, the first data row) is the first non-blank line — Sport Time sometimes
        // prefixes the file with an empty line, so we can't assume it's lines[0].
        var headerIndex = FirstNonBlankIndex(lines);
        var header = headerIndex >= 0 ? SplitLine(lines[headerIndex]) : [];
        var hasHeader = IndexOf(header, ChipColumn) >= 0;

        // With a header, columns are matched by name (order can vary); without one, the reader dropped the
        // header row and we fall back to this format's fixed positions and read that first line as data too.
        var layout = hasHeader
            ? new ColumnLayout(
                Chip: IndexOf(header, ChipColumn),
                ReadAt: IndexOf(header, ReadAtColumn),
                Start: IndexOf(header, StartTimeColumn),
                Finish: IndexOf(header, FinishTimeColumn),
                FirstPunch: NextOrNone(IndexOf(header, PunchCountColumn)))
            : HeaderlessLayout;

        if (hasHeader && layout.Chip < 0)
            throw new ReadoutFormatException(
                $"The file has no '{ChipColumn}' header column; it is not a Sport Time readout export.");

        var records = new List<ChipReadRecord>();
        // With a header, data starts after the header line; a headerless file is all data (blank lines below
        // are skipped in the loop). Either way, start at the header line and skip it only when it's a header.
        for (var i = hasHeader ? headerIndex + 1 : 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Length == 0)
                continue;

            var fields = SplitLine(line);
            var chip = Field(fields, layout.Chip).Trim();
            if (chip.Length == 0)
                continue;

            records.Add(BuildRecord(fields, layout, chip));
        }

        return new ChipReadData { SourceFormat = SourceFormat, Records = records };
    }

    private static ChipReadRecord BuildRecord(IReadOnlyList<string> fields, ColumnLayout layout, string chip)
    {
        var (finishTime, finishDow) = SplitTimeAndDow(Field(fields, layout.Finish));
        var (startTime, startDow) = SplitTimeAndDow(Field(fields, layout.Start));
        // Anchor the synthetic base date's weekday to the finish's DOW, else the start's: every time without a
        // weekday (the punches, as a rule) lands on the base day, so a dated start must agree with it. With an
        // arbitrary base weekday a runner who never punched the finish had the start counted back to "its"
        // weekday — a whole day before the punches (S→first control 24:03:41 on a DNF, 2026-09-27). Only when
        // neither carries a weekday is the base arbitrary, and the monotonic fallback takes over.
        var baseDate = AnchorBase(finishDow ?? startDow);

        var finish = ReadoutTimeResolver.Resolve(baseDate, finishTime, finishDow, laterAnchor: null);

        var (raw, punches) = ReadPunches(fields, layout.FirstPunch, baseDate, finish);

        var startAnchor = punches.FirstOrDefault(p => p.Time is not null)?.Time ?? finish;
        var start = ReadoutTimeResolver.Resolve(baseDate, startTime, startDow, startAnchor);

        return new ChipReadRecord
        {
            ChipNumber = chip,
            StartTime = start,
            FinishTime = finish,
            Punches = punches,
            // "read at" is a time of day with no date, but it only has to differ between two read-outs
            // of the same chip, so it is taken raw and never parsed.
            ReadMark = Field(fields, layout.ReadAt).Trim()
        };
    }

    // Reads the trailing "N.CN;N.DOW;N.Time" triplets. The dedicated DOW field is empty; the weekday, if
    // any, rides in parentheses after the time. A wholly-empty triplet is a missed punch (skip, keep
    // scanning) or the row's trailing blanks — either way not recorded.
    private static (List<string> Raw, ChipPunch[] Punches) ReadPunches(
        IReadOnlyList<string> fields,
        int firstPunchIndex,
        DateTimeOffset? baseDate,
        DateTimeOffset? finish)
    {
        if (firstPunchIndex < 0)
            return ([], []);

        var codes = new List<string>();
        var times = new List<(TimeSpan? Time, DayOfWeek? Dow)>();
        for (var i = firstPunchIndex; i < fields.Count; i += 3)
        {
            var code = Field(fields, i).Trim();
            var (time, dow) = SplitTimeAndDow(Field(fields, i + 2));
            if (code.Length == 0 && time is null)
                continue;
            codes.Add(code);
            times.Add((time, dow));
        }

        var stamps = ReadoutTimeResolver.ResolvePunches(baseDate, times, finish);
        var punches = new ChipPunch[codes.Count];
        for (var i = 0; i < codes.Count; i++)
            punches[i] = new ChipPunch(codes[i], stamps[i]);
        return (codes, punches);
    }

    private readonly record struct ColumnLayout(int Chip, int ReadAt, int Start, int Finish, int FirstPunch);

    private static int NextOrNone(int index) => index >= 0 ? index + 1 : -1;

    // Returns a base date whose weekday equals the finish's DOW (so ReadoutTimeResolver's weekday rule
    // lands times right), or the plain synthetic base when the finish has no weekday.
    private static DateTimeOffset AnchorBase(DayOfWeek? finishDow)
    {
        if (finishDow is not { } wd)
            return SyntheticBase;
        var shift = ((int)wd - (int)SyntheticBase.DayOfWeek + 7) % 7;
        return SyntheticBase.AddDays(shift);
    }

    // --- Time + weekday parsing

    // Splits a Sport Time value like "11:17:16.187 (Вт)" into its time of day and (optional) weekday. The
    // weekday, when present, is a Ukrainian two-letter code in parentheses; a plain "11:13:54" yields no DOW.
    private static (TimeSpan? Time, DayOfWeek? Dow) SplitTimeAndDow(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
            return (null, null);

        DayOfWeek? dow = null;
        var paren = text.IndexOf('(');
        if (paren >= 0)
        {
            var close = text.IndexOf(')', paren + 1);
            var token = close > paren ? text[(paren + 1)..close] : text[(paren + 1)..];
            dow = ParseUkrainianDow(token);
            text = text[..paren].Trim();
        }

        return (ReadoutTimeResolver.ParseTimeOfDay(text), dow);
    }

    // Ukrainian weekday abbreviations Sport Time writes in parentheses. Case-insensitive; anything else →
    // null (routes through the monotonic fallback).
    private static DayOfWeek? ParseUkrainianDow(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "пн" => DayOfWeek.Monday,
        "вт" => DayOfWeek.Tuesday,
        "ср" => DayOfWeek.Wednesday,
        "чт" => DayOfWeek.Thursday,
        "пт" => DayOfWeek.Friday,
        "сб" => DayOfWeek.Saturday,
        "нд" or "нед" => DayOfWeek.Sunday,
        _ => null
    };

    // --- CSV helpers

    // The first non-blank line — the header (or, for a headerless export, the first data row). Sport Time
    // sometimes prefixes the file with an empty line, so leading blanks are skipped rather than treated as
    // "no content".
    private static string? FirstLine(string content)
    {
        foreach (var raw in content.TrimStart('﻿').Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length != 0)
                return line;
        }
        return null;
    }

    // Index of the first line that isn't empty (ignoring a trailing '\r'), or -1 if every line is blank.
    private static int FirstNonBlankIndex(IReadOnlyList<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
            if (lines[i].TrimEnd('\r').Length != 0)
                return i;
        return -1;
    }

    private static string[] SplitLine(string line) => line.TrimEnd('\r').Split(Delimiter);

    private static string Field(IReadOnlyList<string> fields, int index) =>
        index >= 0 && index < fields.Count ? fields[index] : string.Empty;

    private static int IndexOf(IReadOnlyList<string> columns, string name)
    {
        for (var i = 0; i < columns.Count; i++)
            if (string.Equals(columns[i].Trim(), name, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }
}
