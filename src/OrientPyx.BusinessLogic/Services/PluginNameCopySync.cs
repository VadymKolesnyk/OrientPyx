using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Keeps a competition's copy of its plugins' names (<see cref="CompetitionInfo.PluginsJson"/>, see
/// <see cref="PluginNameCopies"/>) in step with the plugins loaded here — switched on or off, both know their names.
/// Run on opening a competition and after a plugin discipline is chosen. Writes only when the copy actually changes,
/// outside every undo step (the copy is derived).
/// </summary>
public sealed class PluginNameCopySync(IEventStore eventStore, IPluginCatalog? plugins = null)
{
    private static readonly HashSet<string> Builtins = Enum.GetNames<BuiltinDiscipline>().ToHashSet(StringComparer.Ordinal);

    public async Task RefreshAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        var info = await eventStore.GetCompetitionInfoAsync(eventFolderPath, cancellationToken);
        if (info is null)
            return;

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var day in await eventStore.GetDaysAsync(eventFolderPath, cancellationToken))
        {
            used.Add(day.DefaultDiscipline.Value);
            foreach (var gs in await eventStore.GetGroupDaySettingsAsync(eventFolderPath, day.Id, cancellationToken))
                if (gs.DisciplineOverride is { } own)
                    used.Add(own.Value);
        }
        used.RemoveWhere(id => string.IsNullOrEmpty(id) || Builtins.Contains(id));

        var stored = string.IsNullOrWhiteSpace(info.PluginsJson) ? null : info.PluginsJson;
        var json = PluginNameCopies.Serialize(
            PluginNameCopies.Refresh(PluginNameCopies.Parse(stored), plugins?.Plugins ?? [], used));
        if (string.Equals(json, stored, StringComparison.Ordinal))
            return;

        using (Undo.UndoScope.Suppress())
            await eventStore.SetPluginsJsonAsync(eventFolderPath, json, cancellationToken);
    }
}
