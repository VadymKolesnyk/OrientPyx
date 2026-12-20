using System.Globalization;
using System.Text.RegularExpressions;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// What the fill handle of a <see cref="SheetTable"/> writes, worked out from the selected (source) cells of one line —
/// a column for a drag down / up, a row for a drag right / left. Excel / Google Sheets rules, with two deliberate
/// differences: a single time or date is copied like a single number (Ctrl — the series), and several numbers continue
/// only when their step is constant (Excel's best-fit trend would turn bibs into fractions; anything else repeats).
/// <list type="bullet">
/// <item>One number (101), time (10:00) or date (01.05.2010): copied; the series (+1, +1 min, +1 day) with Ctrl.</item>
/// <item>One text ending in a number («Команда 1», «Ч21»): the series 2, 3, …; copied with Ctrl. The last run of
/// digits counts; leading zeros keep their width («A007» → «A008»).</item>
/// <item>Several numbers / times / dates / numbered texts (same prefix and suffix) with a constant step: the series
/// (101, 103 → 105, 107); repeated with Ctrl.</item>
/// <item>Anything else: the source values repeat in order (А, Б → А, Б, А, …).</item>
/// </list>
/// A position is counted from the first source cell (0); a drag up / left gives negative positions, so a series counts
/// down and a repeated list stays in step with the source (the cell just above the source gets its last value).
/// </summary>
public sealed class SheetFillSeries
{
    private readonly IReadOnlyList<string> _values;
    private readonly Func<long, string>? _series;

    private SheetFillSeries(IReadOnlyList<string> values, Func<long, string>? series, bool seriesByDefault)
    {
        _values = values.Count > 0 ? values : [string.Empty];
        _series = series;
        SeriesByDefault = series is not null && seriesByDefault;
    }

    /// <summary>True when the source continues as a series at all, so Ctrl switches between it and a copy.</summary>
    public bool HasSeries => _series is not null;

    /// <summary>True when a plain drag continues the series (Ctrl then copies); false when it copies.</summary>
    public bool SeriesByDefault { get; }

    /// <summary>Whether a drag with the toggle key held (<paramref name="toggle"/>) writes the series.</summary>
    public bool UsesSeries(bool toggle) => HasSeries && SeriesByDefault != toggle;

    /// <summary>The value at <paramref name="position"/> (0 = the first source cell): the series when
    /// <paramref name="series"/> and there is one, else the source values repeated.</summary>
    public string ValueAt(long position, bool series)
    {
        if (series && _series is not null)
            return _series(position);
        var count = _values.Count;
        return _values[(int)(((position % count) + count) % count)];
    }

    /// <summary>Works out the series of the given source values, in line order.</summary>
    public static SheetFillSeries Detect(IReadOnlyList<string> values)
    {
        var tokens = values.Select(Parse).ToList();
        if (tokens.Count == 0)
            return new SheetFillSeries(values, null, false);

        if (tokens.Count == 1)
        {
            return tokens[0] switch
            {
                NumberToken n => new SheetFillSeries(values, NumberSeries(n, 1m, tokens), false),
                TimeToken t => new SheetFillSeries(values, TimeSeries(t, TimeSpan.FromMinutes(1), tokens), false),
                DateToken d => new SheetFillSeries(values, DateSeries(d, 1), false),
                NumberedToken n => new SheetFillSeries(values, NumberedSeries(n, 1m), true),
                _ => new SheetFillSeries(values, null, false),
            };
        }

        if (tokens.All(t => t is NumberToken))
        {
            var numbers = tokens.Cast<NumberToken>().ToList();
            return ConstantStep(numbers.Select(n => n.Value).ToList()) is { } step && step != 0m
                ? new SheetFillSeries(values, NumberSeries(numbers[0], step, tokens), true)
                : new SheetFillSeries(values, null, false);
        }
        if (tokens.All(t => t is TimeToken))
        {
            var times = tokens.Cast<TimeToken>().ToList();
            return ConstantStep(times.Select(t => (decimal)t.Value.Ticks).ToList()) is { } step && step != 0m
                ? new SheetFillSeries(values, TimeSeries(times[0], TimeSpan.FromTicks((long)step), tokens), true)
                : new SheetFillSeries(values, null, false);
        }
        if (tokens.All(t => t is DateToken))
        {
            var dates = tokens.Cast<DateToken>().ToList();
            return ConstantStep(dates.Select(d => (decimal)d.Value.DayNumber).ToList()) is { } step && step != 0m
                ? new SheetFillSeries(values, DateSeries(dates[0], (int)step), true)
                : new SheetFillSeries(values, null, false);
        }
        if (tokens.All(t => t is NumberedToken))
        {
            var numbered = tokens.Cast<NumberedToken>().ToList();
            var first = numbered[0];
            var sameFrame = numbered.All(n => n.Prefix == first.Prefix && n.Suffix == first.Suffix);
            return sameFrame && ConstantStep(numbered.Select(n => n.Number).ToList()) is { } step && step != 0m
                ? new SheetFillSeries(values, NumberedSeries(first, step), true)
                : new SheetFillSeries(values, null, false);
        }
        return new SheetFillSeries(values, null, false);
    }

    // The common difference of consecutive values, or null when they don't step evenly.
    private static decimal? ConstantStep(IReadOnlyList<decimal> values)
    {
        var step = values[1] - values[0];
        for (var i = 2; i < values.Count; i++)
            if (values[i] - values[i - 1] != step)
                return null;
        return step;
    }

    // ── Series

    private static Func<long, string> NumberSeries(NumberToken first, decimal step, IReadOnlyList<Token> tokens)
    {
        // As many decimals as the most precise source value, the separator the source wrote (a comma stays a comma).
        var decimals = tokens.OfType<NumberToken>().Max(n => n.Decimals);
        var separator = tokens.OfType<NumberToken>().FirstOrDefault(n => n.Separator != '\0')?.Separator ?? '.';
        return position =>
        {
            decimal value;
            try { value = first.Value + position * step; }
            catch (OverflowException) { return first.Text; }
            var text = Math.Abs(value).ToString("F" + decimals, CultureInfo.InvariantCulture);
            var dot = text.IndexOf('.');
            var whole = dot < 0 ? text : text[..dot];
            var fraction = dot < 0 ? string.Empty : separator + text[(dot + 1)..];
            return (value < 0 ? "-" : string.Empty) + whole.PadLeft(first.Width, '0') + fraction;
        };
    }

    private static Func<long, string> TimeSeries(TimeToken first, TimeSpan step, IReadOnlyList<Token> tokens)
    {
        var seconds = tokens.OfType<TimeToken>().Any(t => t.HasSeconds) || step.Seconds != 0;
        var day = TimeSpan.TicksPerDay;
        return position =>
        {
            // Round the clock: past midnight starts again at 00:00 (and before it, from 23:59).
            var ticks = (decimal)first.Value.Ticks + position * (decimal)step.Ticks;
            var time = TimeSpan.FromTicks((long)(((ticks % day) + day) % day));
            var hours = first.PadHours ? time.Hours.ToString("00", CultureInfo.InvariantCulture) : time.Hours.ToString(CultureInfo.InvariantCulture);
            var text = hours + ":" + time.Minutes.ToString("00", CultureInfo.InvariantCulture);
            return seconds ? text + ":" + time.Seconds.ToString("00", CultureInfo.InvariantCulture) : text;
        };
    }

    private static Func<long, string> DateSeries(DateToken first, int step) => position =>
    {
        var days = first.Value.DayNumber + position * step;
        if (days < DateOnly.MinValue.DayNumber || days > DateOnly.MaxValue.DayNumber)
            return first.Text;
        var date = DateOnly.FromDayNumber((int)days);
        var day = first.PadDay ? date.Day.ToString("00", CultureInfo.InvariantCulture) : date.Day.ToString(CultureInfo.InvariantCulture);
        var month = first.PadMonth ? date.Month.ToString("00", CultureInfo.InvariantCulture) : date.Month.ToString(CultureInfo.InvariantCulture);
        return day + "." + month + "." + date.Year.ToString("0000", CultureInfo.InvariantCulture);
    };

    // A numbered text never goes below zero: past it the number climbs again (Excel's «Item 1, Item 0, Item 1, …»).
    private static Func<long, string> NumberedSeries(NumberedToken first, decimal step) => position =>
    {
        decimal number;
        try { number = Math.Abs(first.Number + position * step); }
        catch (OverflowException) { return first.Text; }
        return first.Prefix + number.ToString("0", CultureInfo.InvariantCulture).PadLeft(first.Width, '0') + first.Suffix;
    };

    // ── Parsing

    private abstract record Token(string Text);

    private sealed record TextToken(string Text) : Token(Text);

    /// <summary>A number: <see cref="Width"/> &gt; 0 when the integer part is zero-padded («007»).</summary>
    private sealed record NumberToken(string Text, decimal Value, int Decimals, char Separator, int Width) : Token(Text);

    private sealed record TimeToken(string Text, TimeSpan Value, bool HasSeconds, bool PadHours) : Token(Text);

    private sealed record DateToken(string Text, DateOnly Value, bool PadDay, bool PadMonth) : Token(Text);

    /// <summary>A text with a number in it: the last run of digits, and the text around it.</summary>
    private sealed record NumberedToken(string Text, string Prefix, decimal Number, string Suffix, int Width) : Token(Text);

    private static readonly Regex NumberPattern = new(@"^([+-]?)(\d+)(?:([.,])(\d+))?$", RegexOptions.CultureInvariant);
    private static readonly Regex TimePattern = new(@"^(\d{1,2}):(\d{2})(?::(\d{2}))?$", RegexOptions.CultureInvariant);
    private static readonly Regex DatePattern = new(@"^(\d{1,2})\.(\d{1,2})\.(\d{4})$", RegexOptions.CultureInvariant);
    private static readonly Regex NumberedPattern = new(@"^(.*?)(\d+)(\D*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static Token Parse(string? raw)
    {
        var text = raw ?? string.Empty;
        var value = text.Trim();
        if (value.Length == 0)
            return new TextToken(text);

        if (TimePattern.Match(value) is { Success: true } t)
        {
            var hours = int.Parse(t.Groups[1].Value, CultureInfo.InvariantCulture);
            var minutes = int.Parse(t.Groups[2].Value, CultureInfo.InvariantCulture);
            var seconds = t.Groups[3].Success ? int.Parse(t.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
            if (hours < 24 && minutes < 60 && seconds < 60)
                return new TimeToken(text, new TimeSpan(hours, minutes, seconds), t.Groups[3].Success, t.Groups[1].Length == 2);
        }

        if (DatePattern.Match(value) is { Success: true } d)
        {
            var day = int.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture);
            var month = int.Parse(d.Groups[2].Value, CultureInfo.InvariantCulture);
            var year = int.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture);
            if (year >= 1 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                return new DateToken(text, new DateOnly(year, month, day), d.Groups[1].Length == 2, d.Groups[2].Length == 2);
        }

        if (NumberPattern.Match(value) is { Success: true } n && n.Groups[2].Length <= 20)
        {
            var whole = n.Groups[2].Value;
            var fraction = n.Groups[4].Success ? n.Groups[4].Value : string.Empty;
            var number = decimal.Parse(whole + (fraction.Length > 0 ? "." + fraction : string.Empty), CultureInfo.InvariantCulture);
            if (n.Groups[1].Value == "-")
                number = -number;
            return new NumberToken(text, number, fraction.Length, n.Groups[3].Success ? n.Groups[3].Value[0] : '\0', ZeroPadWidth(whole));
        }

        if (NumberedPattern.Match(text) is { Success: true } m && m.Groups[2].Length <= 20)
        {
            var digits = m.Groups[2].Value;
            return new NumberedToken(text, m.Groups[1].Value,
                decimal.Parse(digits, CultureInfo.InvariantCulture), m.Groups[3].Value, ZeroPadWidth(digits));
        }

        return new TextToken(text);
    }

    // «007» keeps three digits; «7» or «70» no padding.
    private static int ZeroPadWidth(string digits) => digits.Length > 1 && digits[0] == '0' ? digits.Length : 0;
}
