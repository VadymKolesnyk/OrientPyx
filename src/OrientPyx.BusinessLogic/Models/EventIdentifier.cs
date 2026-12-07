namespace OrientPyx.BusinessLogic.Models;

/// <summary>Rules for a competition identifier — the folder name under the events path.</summary>
public static class EventIdentifier
{
    /// <summary>
    /// True when <paramref name="identifier"/> can be used as a competition folder name: non-blank, no
    /// path-illegal characters, no separators, and not a navigation token ("." / "..").
    /// The same rule on every OS — Windows' set of illegal characters — because the folder travels: a competition made
    /// on a Mac goes into an archive or is served to a Windows station, where «a:b» or «a\b» could not exist
    /// (<see cref="Path.GetInvalidFileNameChars"/> on macOS / Linux lists only '/' and '\0').
    /// </summary>
    public static bool IsValid(string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            return false;

        if (identifier.IndexOfAny(InvalidChars) >= 0)
            return false;

        return identifier is not "." and not "..";
    }

    // Windows' invalid file-name characters (control characters, < > : " / \ | ? *), plus this OS's own.
    private static readonly char[] InvalidChars = Enumerable.Range(0, 32).Select(c => (char)c)
        .Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*'])
        .Concat(Path.GetInvalidFileNameChars())
        .Distinct()
        .ToArray();
}
