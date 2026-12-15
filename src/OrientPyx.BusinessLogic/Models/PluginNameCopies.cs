using System.Text.Json;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>A plugin the competition uses, as the competition remembers it: its id, display name, version and the
/// names of its disciplines the competition uses.</summary>
public sealed record PluginNameCopy(string Id, string Name, string Version, IReadOnlyList<DisciplineNameCopy> Disciplines);

/// <summary>A plugin discipline's display name by culture name («uk-UA», «en-US»); <see cref="Fallback"/> when the
/// plugin has no translation (its name is plain text).</summary>
public sealed record DisciplineNameCopy(string Id, string Fallback, IReadOnlyDictionary<string, string> Names)
{
    /// <summary>The name in <paramref name="culture"/>, else en-US, else <see cref="Fallback"/>.</summary>
    public string NameIn(string culture) =>
        Names.TryGetValue(culture, out var name) || Names.TryGetValue("en-US", out name) ? name : Fallback;
}

/// <summary>
/// The competition's own copy of its plugins' names (<see cref="CompetitionInfo.PluginsJson"/>): «Потрібен плагін» names
/// the plugin by its display name even on a machine where the plugin is not installed. Built from the loaded plugins
/// (on or off) by <c>PluginNameCopySync</c>.
/// </summary>
public static class PluginNameCopies
{
    /// <summary>The stored copies; blank or unreadable JSON → none.</summary>
    public static IReadOnlyList<PluginNameCopy> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return (JsonSerializer.Deserialize<List<PluginNameCopy>>(json) ?? [])
                .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Id))
                .Select(p => p with { Disciplines = (p.Disciplines ?? []).Where(d => d is not null && !string.IsNullOrWhiteSpace(d.Id)).ToList() })
                .DistinctBy(p => p.Id)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The JSON for <paramref name="plugins"/> (ordered by id, so equal sets give equal text); none → null.</summary>
    public static string? Serialize(IEnumerable<PluginNameCopy> plugins)
    {
        var list = plugins
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .Select(p => p with { Disciplines = p.Disciplines.OrderBy(d => d.Id, StringComparer.Ordinal).ToList() })
            .ToList();
        return list.Count == 0 ? null : JsonSerializer.Serialize(list);
    }

    /// <summary>
    /// The copy for the plugin disciplines <paramref name="used"/>: what a loaded plugin says about a discipline wins,
    /// the stored entry is kept for one no loaded plugin knows, and a discipline no longer used is dropped. Ids that
    /// neither a plugin nor the copy knows (the built-ins) are ignored.
    /// </summary>
    public static IReadOnlyList<PluginNameCopy> Refresh(
        IReadOnlyList<PluginNameCopy> stored, IReadOnlyList<LoadedPlugin> loaded, IReadOnlySet<string> used)
    {
        var result = new Dictionary<string, (string Name, string Version, Dictionary<string, DisciplineNameCopy> Disciplines)>(StringComparer.Ordinal);

        void Add(string pluginId, string name, string version, DisciplineNameCopy discipline)
        {
            if (!result.TryGetValue(pluginId, out var entry))
                result[pluginId] = entry = (name, version, new Dictionary<string, DisciplineNameCopy>(StringComparer.Ordinal));
            entry.Disciplines[discipline.Id] = discipline;
        }

        foreach (var id in used)
        {
            if (FromLoaded(loaded, id) is { } fresh)
                Add(fresh.Plugin.Info.Id, fresh.Plugin.Info.Name, fresh.Plugin.Info.Version, fresh.Discipline);
            else if (stored.FirstOrDefault(p => p.Disciplines.Any(d => d.Id == id)) is { } old)
                Add(old.Id, old.Name, old.Version, old.Disciplines.First(d => d.Id == id));
        }

        return result
            .Select(kv => new PluginNameCopy(kv.Key, kv.Value.Name, kv.Value.Version, kv.Value.Disciplines.Values.ToList()))
            .ToList();
    }

    /// <summary>The loaded plugin providing <paramref name="disciplineId"/> and the discipline's names; null when none.</summary>
    public static (LoadedPlugin Plugin, DisciplineNameCopy Discipline)? FromLoaded(IReadOnlyList<LoadedPlugin> loaded, string disciplineId)
    {
        foreach (var plugin in loaded)
            foreach (var discipline in plugin.Disciplines)
            {
                if (Safe(() => discipline.Id) != disciplineId)
                    continue;
                var key = Safe(() => discipline.Name) ?? disciplineId;
                var names = plugin.Strings
                    .Where(c => c.Value.ContainsKey(key))
                    .ToDictionary(c => c.Key, c => c.Value[key], StringComparer.OrdinalIgnoreCase);
                return (plugin, new DisciplineNameCopy(disciplineId, key, names));
            }
        return null;
    }

    // Plugin code: a throwing property must not break the copy or the banner.
    private static string? Safe(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
