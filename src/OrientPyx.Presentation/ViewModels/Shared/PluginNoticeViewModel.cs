using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Disciplines.Plugins;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Shared;

/// <summary>
/// The plugin banners above every page: «Потрібен плагін» while the active day uses a discipline whose plugin is
/// missing or disabled (Р-2), and a one-per-session notice when plugin code failed and the built-in rules were used
/// instead (Р-3).
/// </summary>
public sealed partial class PluginNoticeViewModel : ObservableObject
{
    private readonly ISessionService _session;
    private readonly ICompetitionEditorService _editor;
    private readonly IDisciplineStrategyProvider _strategies;
    private readonly IWorkspaceMode _mode;
    private readonly IPluginCatalog _plugins;
    private IReadOnlyList<DisciplineId> _missing = [];
    private IReadOnlyList<PluginNameCopy> _copies = [];
    private (string PluginId, DisciplineId Fallback)? _failure;

    public PluginNoticeViewModel(
        ILocalizationService localization, ISessionService session, ICompetitionEditorService editor,
        IDisciplineStrategyProvider strategies, PluginRuntimeErrors errors, IDataChangeBus bus, IWorkspaceMode mode,
        IPluginCatalog plugins)
    {
        _mode = mode;
        _plugins = plugins;
        Localization = localization;
        _session = session;
        _editor = editor;
        _strategies = strategies;
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => RefreshAsync().Forget());
        // Someone else (another station, or the host) changed a day's or a group's discipline: re-check. Own writes are
        // skipped like the pages do — the page that made them refreshed the banner already (via the session).
        bus.Changed += (_, change) =>
        {
            if (change.Area is not (DataArea.Days or DataArea.GroupDaySettings or DataArea.Any))
                return;
            if (change.Area != DataArea.Any && string.Equals(change.Origin, _mode.SelfOrigin, StringComparison.Ordinal))
                return;
            if (change.Area != DataArea.Any && _session.CurrentEvent is { } ev
                && !string.Equals(change.EventFolderPath, ev.FolderPath, StringComparison.OrdinalIgnoreCase))
                return;
            Dispatcher.UIThread.Post(() => RefreshAsync().Forget());
        };
        errors.FirstFailure += (pluginId, _, fallback) =>
            Dispatcher.UIThread.Post(() =>
            {
                _failure = (pluginId, fallback);
                RaiseTexts();
            });
        Localization.PropertyChanged += (_, _) => RaiseTexts();
    }

    public ILocalizationService Localization { get; }

    public string MissingText => _missing.Count == 0
        ? string.Empty
        : MissingPluginText.Format(Localization, _plugins, _copies, _missing);

    public bool HasMissing => _missing.Count > 0;

    public string FailureText => _failure is { } f
        ? string.Format(Localization.Get("Banner.PluginFailed"), f.PluginId,
            DisciplineLabels.Of(_strategies.For(f.Fallback), Localization))
        : string.Empty;

    public bool HasFailure => _failure is not null;

    [RelayCommand]
    private void DismissFailure()
    {
        _failure = null;
        RaiseTexts();
    }

    /// <summary>Re-checks the active day's disciplines (also after a day's or group's discipline was edited).</summary>
    public async Task RefreshAsync()
    {
        IReadOnlyList<DisciplineId> missing = [];
        IReadOnlyList<PluginNameCopy> copies = [];
        if (_session.CurrentDay is { } day)
        {
            try
            {
                var used = await Task.Run(() => _editor.GetDayDisciplinesAsync(day.Id));
                missing = used.Where(id => _strategies.For(id).IsUnknown).ToList();
                if (missing.Count > 0)
                    copies = await Task.Run(() => _editor.GetPluginNameCopiesAsync());
            }
            catch (Exception)
            {
                // A banner is best-effort; the pages report real failures themselves.
            }
        }
        _missing = missing;
        _copies = copies;
        RaiseTexts();
    }

    private void RaiseTexts()
    {
        OnPropertyChanged(nameof(MissingText));
        OnPropertyChanged(nameof(HasMissing));
        OnPropertyChanged(nameof(FailureText));
        OnPropertyChanged(nameof(HasFailure));
    }
}
