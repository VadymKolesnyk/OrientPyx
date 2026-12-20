using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Services.Results;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>What a station offset is for.</summary>
public enum ClockOffsetKind { Start, Finish, Control }

/// <summary>One offset of <see cref="ClockOffsets"/>: the start, the finish or the control <see cref="Code"/>.</summary>
public sealed record ClockOffsetEntry(ClockOffsetKind Kind, string Code, TimeSpan Offset);

/// <summary>
/// «Поправка часу станцій» of a day: how much each station's clock is off — the start, the finish and every control by
/// code. The offset is added to the station's time when the results are judged; the stored read-outs stay as read.
/// Full <see cref="TimeSpan"/> precision, never rounded. Stored as <c>EventDay.ClockOffsetsJson</c>:
/// <c>{"start":"01:00:00","finish":"-00:00:30","controls":{"45":"01:00:00"}}</c>; a zero offset has no entry.
/// </summary>
public sealed class ClockOffsets
{
    /// <summary>No offsets.</summary>
    public static readonly ClockOffsets Empty = new(TimeSpan.Zero, TimeSpan.Zero, new Dictionary<string, TimeSpan>());

    private readonly Dictionary<string, TimeSpan> _controls;

    public ClockOffsets(TimeSpan start, TimeSpan finish, IReadOnlyDictionary<string, TimeSpan> controls)
    {
        Start = start;
        Finish = finish;
        _controls = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, offset) in controls)
        {
            var key = code.Trim();
            if (key.Length > 0 && offset != TimeSpan.Zero)
                _controls[key] = offset;
        }
    }

    /// <summary>The start station's offset (the read-out's start time).</summary>
    public TimeSpan Start { get; }

    /// <summary>The finish station's offset (the read-out's finish time).</summary>
    public TimeSpan Finish { get; }

    /// <summary>The control stations' offsets by code (only non-zero ones).</summary>
    public IReadOnlyDictionary<string, TimeSpan> Controls => _controls;

    /// <summary>True when nothing is shifted.</summary>
    public bool IsEmpty => Start == TimeSpan.Zero && Finish == TimeSpan.Zero && _controls.Count == 0;

    /// <summary>The offset of control <paramref name="code"/> (zero when none).</summary>
    public TimeSpan For(string code) => _controls.TryGetValue((code ?? string.Empty).Trim(), out var o) ? o : TimeSpan.Zero;

    /// <summary>This with the control <paramref name="code"/>'s offset set (zero removes it).</summary>
    public ClockOffsets WithControl(string code, TimeSpan offset)
    {
        var controls = new Dictionary<string, TimeSpan>(_controls, StringComparer.OrdinalIgnoreCase)
        {
            [code.Trim()] = offset
        };
        return new ClockOffsets(Start, Finish, controls);
    }

    /// <summary>This with the start and finish offsets replaced.</summary>
    public ClockOffsets WithStartFinish(TimeSpan start, TimeSpan finish) => new(start, finish, _controls);

    /// <summary>This with the offset of control <paramref name="from"/> moved to <paramref name="to"/> (a КП renamed).</summary>
    public ClockOffsets Renamed(string from, string to)
    {
        var offset = For(from);
        if (offset == TimeSpan.Zero || string.Equals(from.Trim(), to.Trim(), StringComparison.OrdinalIgnoreCase))
            return this;
        var controls = new Dictionary<string, TimeSpan>(_controls, StringComparer.OrdinalIgnoreCase);
        controls.Remove(from.Trim());
        controls[to.Trim()] = offset;
        return new ClockOffsets(Start, Finish, controls);
    }

    /// <summary>Reads the stored JSON; blank or damaged text gives <see cref="Empty"/>.</summary>
    public static ClockOffsets Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Empty;
        try
        {
            var dto = JsonSerializer.Deserialize<Dto>(json);
            if (dto is null)
                return Empty;
            var controls = new Dictionary<string, TimeSpan>();
            foreach (var (code, text) in dto.Controls ?? [])
                if (TryParseStored(text, out var offset))
                    controls[code] = offset;
            TryParseStored(dto.Start, out var start);
            TryParseStored(dto.Finish, out var finish);
            var result = new ClockOffsets(start, finish, controls);
            return result.IsEmpty ? Empty : result;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    private static bool TryParseStored(string? text, out TimeSpan offset) =>
        TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out offset);

    /// <summary>The stored JSON; blank for none.</summary>
    public string Serialize()
    {
        if (IsEmpty)
            return string.Empty;
        var dto = new Dto
        {
            Start = Start == TimeSpan.Zero ? null : Start.ToString("c", CultureInfo.InvariantCulture),
            Finish = Finish == TimeSpan.Zero ? null : Finish.ToString("c", CultureInfo.InvariantCulture),
            Controls = _controls.Count == 0
                ? null
                : _controls.OrderBy(p => long.TryParse(p.Key, out var n) ? n : long.MaxValue)
                    .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(p => p.Key, p => p.Value.ToString("c", CultureInfo.InvariantCulture))
        };
        return JsonSerializer.Serialize(dto, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
    }

    /// <summary>
    /// A shifted COPY of <paramref name="readout"/>: <c>StartTime</c>, <c>FinishTime</c> and the time of every punch moved
    /// by the offsets; <c>Punches</c>, <c>ContentKey</c>, the order of the punches and everything else stay. The same
    /// instance when there is nothing to shift.
    /// </summary>
    public FinishReadout Apply(FinishReadout readout)
    {
        if (IsEmpty)
            return readout;

        var punchTimes = readout.PunchTimes;
        if (_controls.Count > 0 && !string.IsNullOrWhiteSpace(punchTimes))
        {
            var shifted = CourseCodes.DecodePunchTimes(punchTimes)
                .Select(p => p.Time is { } t ? new ChipPunch(p.ControlCode, t + For(p.ControlCode)) : p);
            punchTimes = CourseCodes.EncodePunchTimes(shifted);
        }

        return new FinishReadout
        {
            Id = readout.Id,
            EventDayId = readout.EventDayId,
            Order = readout.Order,
            ChipNumber = readout.ChipNumber,
            StartTime = readout.StartTime + Start,
            FinishTime = readout.FinishTime + Finish,
            Punches = readout.Punches,
            PunchTimes = punchTimes,
            ContentKey = readout.ContentKey,
            ManualStatus = readout.ManualStatus,
            CreatedAt = readout.CreatedAt
        };
    }

    /// <summary>True when <see cref="Apply"/> would move something of <paramref name="readout"/>.</summary>
    public bool Affects(FinishReadout readout) => EntriesFor(readout).Count > 0;

    /// <summary>Every offset set, start and finish first, then the controls by code.</summary>
    public IReadOnlyList<ClockOffsetEntry> Entries
    {
        get
        {
            var list = new List<ClockOffsetEntry>();
            if (Start != TimeSpan.Zero)
                list.Add(new ClockOffsetEntry(ClockOffsetKind.Start, string.Empty, Start));
            if (Finish != TimeSpan.Zero)
                list.Add(new ClockOffsetEntry(ClockOffsetKind.Finish, string.Empty, Finish));
            list.AddRange(_controls
                .OrderBy(p => long.TryParse(p.Key, out var n) ? n : long.MaxValue)
                .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Select(p => new ClockOffsetEntry(ClockOffsetKind.Control, p.Key, p.Value)));
            return list;
        }
    }

    /// <summary>The offsets that move something of <paramref name="readout"/> (its start, finish, or a punched control).</summary>
    public IReadOnlyList<ClockOffsetEntry> EntriesFor(FinishReadout readout)
    {
        if (IsEmpty)
            return [];
        var punched = _controls.Count == 0
            ? new HashSet<string>()
            : CourseCodes.DecodePunchTimes(readout.PunchTimes)
                .Where(p => p.Time is not null)
                .Select(p => p.ControlCode.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Entries.Where(e => e.Kind switch
        {
            ClockOffsetKind.Start => readout.StartTime is not null,
            ClockOffsetKind.Finish => readout.FinishTime is not null,
            _ => punched.Contains(e.Code)
        }).ToList();
    }

    /// <summary>
    /// Reads «±г:хв:с» (hours optional, seconds may have a fraction, «.» or «,»); blank = zero. False for anything else.
    /// </summary>
    public static bool TryParseText(string? text, out TimeSpan offset)
    {
        offset = TimeSpan.Zero;
        var s = (text ?? string.Empty).Trim().Replace(',', '.');
        if (s.Length == 0)
            return true;
        var negative = false;
        if (s[0] is '+' or '-')
        {
            negative = s[0] == '-';
            s = s[1..].Trim();
        }
        var parts = s.Split(':');
        if (parts.Length > 3 || parts.Any(p => p.Length == 0))
            return false;
        if (!decimal.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds))
            return false;
        var minutes = 0;
        var hours = 0;
        if (parts.Length >= 2 && !int.TryParse(parts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out minutes))
            return false;
        if (parts.Length == 3 && !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hours))
            return false;
        if ((parts.Length >= 2 && seconds >= 60) || (parts.Length == 3 && minutes >= 60))
            return false;
        var ticks = (long)Math.Round((hours * 3600m + minutes * 60m + seconds) * TimeSpan.TicksPerSecond);
        offset = TimeSpan.FromTicks(negative ? -ticks : ticks);
        return true;
    }

    /// <summary>An offset as typed: «+1:00:00», «-0:00:30», «+0:00:00.5»; blank for zero.</summary>
    public static string FormatText(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero)
            return string.Empty;
        var abs = offset.Duration();
        var text = $"{(int)abs.TotalHours}:{abs.Minutes:00}:{abs.Seconds:00}";
        var fraction = abs.Ticks % TimeSpan.TicksPerSecond;
        if (fraction != 0)
            text += "." + fraction.ToString("0000000", CultureInfo.InvariantCulture).TrimEnd('0');
        return (offset < TimeSpan.Zero ? "-" : "+") + text;
    }

    private sealed class Dto
    {
        [JsonPropertyName("start")] public string? Start { get; set; }
        [JsonPropertyName("finish")] public string? Finish { get; set; }
        [JsonPropertyName("controls")] public Dictionary<string, string>? Controls { get; set; }
    }
}
