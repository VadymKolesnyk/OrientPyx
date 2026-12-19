using System.Text;

namespace OrientPyx.BusinessLogic.Services.AutoExport;

/// <summary>
/// The command after an auto-export write, as typed on the page: the arguments split like a command line (spaces
/// separate, double quotes group, <c>""</c> inside quotes is a quote) and the placeholder replaced in each argument, so a
/// path with spaces stays one argument. No shell ever sees it.
/// </summary>
public static class AutoExportCommandLine
{
    /// <summary>The arguments of <paramref name="text"/>, one per item.</summary>
    public static IReadOnlyList<string> Split(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < text.Length && text[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken)
                    result.Add(current.ToString());
                current.Clear();
                hasToken = false;
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }
        if (hasToken)
            result.Add(current.ToString());
        return result;
    }

    /// <summary>True when the arguments name the written file (then the command runs once per written file).</summary>
    public static bool NamesFile(string arguments) =>
        arguments.Contains(Models.AutoExportSettings.FilePlaceholder, StringComparison.OrdinalIgnoreCase);

    /// <summary>The arguments with the placeholder replaced by <paramref name="filePath"/> (null leaves them as typed).</summary>
    public static IReadOnlyList<string> Expand(string arguments, string? filePath) =>
        Split(arguments)
            .Select(a => filePath is null
                ? a
                : a.Replace(Models.AutoExportSettings.FilePlaceholder, filePath, StringComparison.OrdinalIgnoreCase))
            .ToList();
}
