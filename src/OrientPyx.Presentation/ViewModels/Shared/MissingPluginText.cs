using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Shared;

/// <summary>
/// «Потрібен плагін …» for disciplines with no strategy (Р-2). Names come from the competition's own copy
/// (<see cref="PluginNameCopies"/>), else from a plugin installed here but switched off, else the stored id and its
/// plugin prefix are shown.
/// </summary>
public static class MissingPluginText
{
    public static string Format(
        ILocalizationService localization, IPluginCatalog plugins, IReadOnlyList<PluginNameCopy> copies,
        IReadOnlyList<DisciplineId> ids)
    {
        var culture = localization.CurrentCulture.Name;
        var names = ids.Select(id => Resolve(plugins, copies, id.Value, culture)).ToList();
        return string.Format(localization.Get("Banner.MissingPlugin"),
            string.Join(", ", names.Select(n => n.Discipline)),
            string.Join(", ", names.Select(n => n.Plugin).Distinct()));
    }

    private static (string Discipline, string Plugin) Resolve(
        IPluginCatalog plugins, IReadOnlyList<PluginNameCopy> copies, string id, string culture)
    {
        foreach (var copy in copies)
            if (copy.Disciplines.FirstOrDefault(d => d.Id == id) is { } discipline)
                return (discipline.NameIn(culture), copy.Name);

        if (PluginNameCopies.FromLoaded(plugins.Plugins, id) is { } loaded)
            return (loaded.Discipline.NameIn(culture), loaded.Plugin.Info.Name);

        return (id, id.Split('.')[0]);
    }
}
