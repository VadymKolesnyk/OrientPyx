namespace OrientPyx.DataAccess.Network.Diagnostics;

/// <summary>An enabled inbound Windows firewall rule that blocks this program: the program path as the rule spells it and
/// the profiles it acts in (<c>Domain</c>, <c>Private</c>, <c>Public</c>; empty = all).</summary>
public sealed record WindowsFirewallBlock(string Program, IReadOnlyList<string> Profiles)
{
    /// <summary>Does the rule act on a network of <paramref name="category"/> (<see cref="INetworkEnvironment.WindowsNetworkProfileAsync"/>)?
    /// An unknown category counts as yes.</summary>
    public bool AppliesTo(string? category)
        => category is null || Profiles.Count == 0 || Profiles.Any(p => category.Contains(p, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Reads the firewall rules Windows keeps in the registry (<c>v2.31|Action=Block|Active=TRUE|Dir=In|Protocol=6|Profile=Public|App=…|</c>):
/// unlike the output of <c>netsh</c> they are the same in every language of Windows. Windows writes such blocking rules
/// itself when its «allow access?» window is dismissed, and they win over any allowing rule.
/// </summary>
public static class WindowsFirewallRules
{
    public const string RegistryKey = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    /// <summary>The enabled inbound rules among <paramref name="rules"/> that block TCP or UDP for <paramref name="applicationPath"/>.</summary>
    public static IReadOnlyList<WindowsFirewallBlock> Blocking(IEnumerable<string> rules, string applicationPath)
    {
        var result = new List<WindowsFirewallBlock>();
        foreach (var rule in rules)
        {
            var fields = rule.Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(f => f.Split('=', 2))
                .Where(f => f.Length == 2)
                .ToLookup(f => f[0], f => f[1], StringComparer.OrdinalIgnoreCase);

            bool Is(string field, string value) => string.Equals(fields[field].FirstOrDefault(), value, StringComparison.OrdinalIgnoreCase);
            if (!Is("Action", "Block") || !Is("Active", "TRUE") || !Is("Dir", "In"))
                continue;
            if (fields["Protocol"].FirstOrDefault() is not (null or "6" or "17"))
                continue;
            if (fields["App"].FirstOrDefault() is not { Length: > 0 } program
                || !string.Equals(Environment.ExpandEnvironmentVariables(program), applicationPath, StringComparison.OrdinalIgnoreCase))
                continue;
            result.Add(new WindowsFirewallBlock(program, fields["Profile"].ToList()));
        }
        return result;
    }
}
