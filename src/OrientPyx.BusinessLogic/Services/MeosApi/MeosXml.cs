using System.Globalization;
using System.Text;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.MeosApi;

/// <summary>
/// The XML of MeOS's own answers (its <c>xmlparser</c>): one element per line, no indentation, MeOS's escaping. A leaf
/// with no value is self-closing (<c>&lt;org id="3"/&gt;</c>); a text element is always written open and closed
/// (<c>&lt;ExternalId&gt;&lt;/ExternalId&gt;</c>), as MeOS's plain <c>write(tag, value)</c> does. Also MeOS's number parsing
/// (<c>atoi</c>) and time texts.
/// </summary>
internal static class MeosXml
{
    /// <summary>The declaration and the two blank lines MeOS starts an answer with.</summary>
    public const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n\n\n";

    /// <summary>MeOS's text for a time it has not got (<c>formatTime</c> of 0 or less): an en dash.</summary>
    public const string NoTime = "–";

    // <tag a="…">value</tag>, or <tag a="…"/> with no value.
    public static StringBuilder Leaf(StringBuilder sb, string tag, IEnumerable<(string Name, string Value)> attributes, string value)
    {
        sb.Append('<').Append(tag);
        Attributes(sb, attributes);
        if (value.Length == 0)
            return sb.Append("/>\n");
        return sb.Append('>').Append(Encode(value)).Append("</").Append(tag).Append(">\n");
    }

    public static string Leaf(string tag, IEnumerable<(string Name, string Value)> attributes, string value) =>
        Leaf(new StringBuilder(), tag, attributes, value).ToString();

    // <tag>value</tag>, empty or not.
    public static StringBuilder Text(StringBuilder sb, string tag, string value) =>
        sb.Append('<').Append(tag).Append('>').Append(Encode(value)).Append("</").Append(tag).Append(">\n");

    public static StringBuilder Open(StringBuilder sb, string tag, IEnumerable<(string Name, string Value)> attributes)
    {
        sb.Append('<').Append(tag);
        Attributes(sb, attributes);
        return sb.Append(">\n");
    }

    public static StringBuilder Close(StringBuilder sb, string tag) => sb.Append("</").Append(tag).Append(">\n");

    // MeOS's encodeXML; any other character XML 1.0 does not allow becomes a space.
    public static string Encode(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\n': sb.Append("&#10;"); break;
                case '\r': sb.Append("&#13;"); break;
                case '\t': sb.Append(ch); break;
                default: sb.Append(ch < ' ' || ch >= (char)0xFFFE ? ' ' : ch); break;
            }
        }
        return sb.ToString();
    }

    public static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>C's <c>atoi</c>, as MeOS reads a number parameter: leading blanks, a sign, the digits up to the first
    /// other character; 0 when there are none.</summary>
    public static int Atoi(string? text)
    {
        var s = (text ?? string.Empty).TrimStart();
        var i = 0;
        var negative = false;
        if (i < s.Length && s[i] is '+' or '-')
            negative = s[i++] == '-';
        long value = 0;
        for (; i < s.Length && s[i] is >= '0' and <= '9'; i++)
            value = Math.Min(value * 10 + (s[i] - '0'), int.MaxValue);
        return (int)(negative ? -value : value);
    }

    /// <summary>A clock time as MeOS's <c>formatTimeHMS</c> writes one: «HH:MM:SS» (fractions dropped).</summary>
    public static string Clock(TimeSpan time)
    {
        var ticks = time.Ticks % TimeSpan.TicksPerDay;
        var t = TimeSpan.FromTicks(ticks < 0 ? ticks + TimeSpan.TicksPerDay : ticks);
        return t.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>A running time as MeOS's <c>formatTime</c> writes one — «m:ss», «h:mm:ss» from an hour — through
    /// <see cref="ShownTime"/> (fractions only with <paramref name="decimals"/>); the en dash for none.</summary>
    public static string Span(TimeSpan? time, int decimals = 0) =>
        time is { } t && t > TimeSpan.Zero ? ShownTime.Span(t, decimals) : NoTime;

    private static void Attributes(StringBuilder sb, IEnumerable<(string Name, string Value)> attributes)
    {
        foreach (var (name, value) in attributes)
            sb.Append(' ').Append(name).Append("=\"").Append(Encode(value)).Append('"');
    }
}

/// <summary>A request the API refuses: the HTTP status and the text after MeOS's «Error (MeOS): ».</summary>
internal sealed class MeosApiRefusal(int status, string message) : Exception(message)
{
    public int Status { get; } = status;

    /// <summary>MeOS's refusal of a request it cannot carry out (its <c>meosException</c>): «Error: …», HTTP 200 as in
    /// MeOS.</summary>
    public static MeosApiRefusal Meos(string message) => new(200, "Error: " + message);

    /// <summary>A MeOS parameter OrientPyx has no data for, refused the same way.</summary>
    public static MeosApiRefusal NotSupported(string parameter, string why) =>
        Meos($"Not supported by OrientPyx: {parameter} ({why})");
}
