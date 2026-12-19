using System.Text;

namespace OrientPyx.BusinessLogic.Models.Mop;

/// <summary>
/// One POST to a MOP server: the URL, the competition id and password the server gave (headers <c>competition</c> and
/// <c>pwd</c>), the XML document, and whether a body over 1 KB may go zipped (<c>application/zip</c>, one entry).
/// </summary>
public sealed record MopUploadRequest(string Url, string CompetitionId, string? Password, string Body, bool Compress)
{
    /// <summary>MeOS zips only a body larger than this (counted on the wire, line ends as CR LF).</summary>
    public const int CompressAbove = 1024;

    /// <summary>With <see cref="Compress"/>: zip even a small body. MeOS decides once per send, on its first part, and
    /// sends every later part the same way (a small last part of a zipped send is zipped too).</summary>
    public bool ForceZip { get; init; }

    /// <summary>
    /// The <c>competition</c> header as MeOS sends it (<c>OnlineInput::sanitizeId</c>): white space skipped, the Latin
    /// letters and digits up to the first other character, «0» when none.
    /// </summary>
    public static string CompetitionHeader(string? id)
    {
        var sb = new StringBuilder();
        foreach (var ch in id ?? string.Empty)
        {
            if (char.IsWhiteSpace(ch))
                continue;
            if (char.IsAsciiLetterOrDigit(ch))
                sb.Append(ch);
            else
                break;
        }
        return sb.Length == 0 ? "0" : sb.ToString();
    }
}

/// <summary>The server's answer: its status, whether the body went zipped, and the answer text (for the log).</summary>
public sealed record MopUploadAnswer(MopServerStatus Status, bool Compressed, string Text);

/// <summary>A MOP server's <c>&lt;MOPStatus status="…"/&gt;</c>.</summary>
public enum MopServerStatus
{
    /// <summary><c>OK</c> — the document is stored.</summary>
    Ok,

    /// <summary><c>BADCMP</c> — no such competition id on the server.</summary>
    BadCompetition,

    /// <summary><c>BADPWD</c> — wrong password.</summary>
    BadPassword,

    /// <summary><c>NOZIP</c> — the server cannot read a zipped body.</summary>
    NoZip,

    /// <summary><c>ERROR</c> — the server failed.</summary>
    Error,

    /// <summary>A <c>MOPStatus</c> with another value.</summary>
    Unknown,

    /// <summary>The answer is not a MOP status at all (an HTML page, a proxy's text) — a server error.</summary>
    NotMop
}

/// <summary>
/// A MOP server refused a document (<see cref="MopServerStatus"/> other than OK) — thrown by <c>MopPublisher</c>, so an
/// <c>OutputRunner</c> tick counts it as a failure. <see cref="Detail"/> is the server's answer, trimmed.
/// </summary>
public sealed class MopServerException(MopServerStatus status, string detail)
    : Exception($"MOP server: {status} ({detail})")
{
    public MopServerStatus Status { get; } = status;

    public string Detail { get; } = detail;
}
