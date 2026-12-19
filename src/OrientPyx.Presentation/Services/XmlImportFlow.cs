using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// Default <see cref="IXmlImportFlow"/>. Parses the file off the UI thread, shows the shared
/// two-toggle modal, then imports control points and groups for the current day under the busy
/// overlay. See <see cref="IXmlImportFlow"/> for the single-action rationale.
/// </summary>
public sealed class XmlImportFlow : IXmlImportFlow
{
    // Stable toggle keys shared with the modal result.
    private const string ReplaceControlPointsKey = "replaceControlPoints";
    private const string UpdateGroupsKey = "updateGroups";

    private readonly ILocalizationService _localization;
    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IIofXmlParser _xmlParser;
    private readonly ICourseNameSplitter _splitter;
    private readonly IDialogService _dialogs;
    private readonly IBusyService _busy;
    private readonly IDisciplineStrategyProvider _strategies;

    public XmlImportFlow(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IIofXmlParser xmlParser,
        ICourseNameSplitter splitter,
        IDialogService dialogs,
        IBusyService busy,
        IDisciplineStrategyProvider strategies)
    {
        _localization = localization;
        _editor = editor;
        _session = session;
        _xmlParser = xmlParser;
        _splitter = splitter;
        _dialogs = dialogs;
        _busy = busy;
        _strategies = strategies;
    }

    public async Task<bool> RunAsync(string xml, string? fileName = null, byte[]? content = null)
    {
        if (_session.CurrentDay is null || string.IsNullOrWhiteSpace(xml))
            return false;

        // A participant file, a class list (from «КП») or an organisation list: name the page that imports it.
        if (await WrongXmlFileHint.ShowAsync(xml, _localization, _dialogs, XmlImportPage.Courses))
            return false;

        // Parse up front (off the UI thread) so a malformed file is reported before the options modal. A file of several
        // races (IOF 3.0, one RaceCourseData each) reads the race numbered like the day; failing that, ask which one.
        var dayNumber = _session.CurrentDay?.Number;
        var outcome = await _busy.RunAsync(() => Task.FromResult(Parse(xml, dayNumber)));
        if (!outcome.Success)
        {
            await _dialogs.ShowImportOptionsAsync(new ImportOptionsViewModel(
                _localization,
                titleKey: "Import.Title",
                messageKey: "Import.Error",
                options: []));
            return false;
        }
        if (outcome.Data!.RaceUnresolved)
        {
            var race = await ChooseRaceAsync(outcome.Data.RaceNumbers);
            if (race is null)
                return false; // cancelled
            outcome = await _busy.RunAsync(() => Task.FromResult(Parse(xml, race)));
            if (!outcome.Success)
                return false;
        }

        // Preprocessing: review/edit the groups each course splits into (e.g. "ЧЖ55" → "Ч55", "Ж55") and choose how a
        // course with variations imports (scatter / relay) before importing. The day's relay groups and type seed that
        // choice. Returns the rewritten course data, or null if the user cancelled here.
        var dayRows = await _busy.RunAsync(() => _editor.GetGroupDayRowsAsync());
        bool IsRelay(DisciplineId id) => _strategies.For(id).Competitors == CompetitorModel.TeamWithLegs;
        var relayGroups = new Dictionary<string, RelayCourseMode>(TextKey.Comparer);
        foreach (var row in dayRows.Where(r => IsRelay(r.DisciplineOverride ?? r.DayDefaultDiscipline)))
            relayGroups.TryAdd(row.Name.Trim(), row.CourseMode);
        var split = await _dialogs.ShowSplitGroupsAsync(new SplitGroupsViewModel(
            _localization, _splitter, outcome.Data!, _session.CurrentDay is { } day && IsRelay(day.DefaultDiscipline), relayGroups));
        if (split is null)
            return false; // cancelled in the splitter

        var dialog = new ImportOptionsViewModel(
            _localization,
            titleKey: "Import.Title",
            messageKey: "Import.Message",
            options:
            [
                new ImportOption(ReplaceControlPointsKey, "Import.ReplaceControlPoints", isChecked: true),
                new ImportOption(UpdateGroupsKey, "Import.UpdateGroups", isChecked: true)
            ]);

        var result = await _dialogs.ShowImportOptionsAsync(dialog);
        if (result is null)
            return false; // cancelled

        var replaceControlPoints = result.Get(ReplaceControlPointsKey, fallback: true);
        var updateGroups = result.Get(UpdateGroupsKey, fallback: true);
        var data = split;

        // One file, one action: import control points first (so groups can compute distances from the
        // freshly saved points), then groups. Finally archive the original file into the day's folder
        // (skipped when no file was supplied, e.g. a non-file source).
        var groupResult = await _busy.RunAsync(async () =>
        {
            await _editor.ImportControlPointsAsync(data, replaceControlPoints);
            var groups = await _editor.ImportGroupsAsync(data, updateGroups);

            if (!string.IsNullOrEmpty(fileName) && content is not null)
                await _editor.SaveDayFileAsync(fileName, content);

            return groups;
        });

        // On a Scatter day, groups whose imported course had only one running order were forced to
        // «Заданий напрямок» — tell the user which ones, so the discipline change is not silent.
        if (groupResult.ScatterFallbackGroups.Count > 0)
        {
            var names = string.Join(", ", groupResult.ScatterFallbackGroups);
            await _dialogs.ShowImportOptionsAsync(ImportOptionsViewModel.Plain(
                _localization,
                titleKey: "Import.Title",
                message: string.Format(_localization.Get("Import.ScatterFallbackMessage"), names)));
        }

        // Courses the file gives with a choice became «mixed» patterns — say which groups changed their type.
        if (groupResult.MixedGroups.Count > 0)
        {
            var names = string.Join(", ", groupResult.MixedGroups);
            await _dialogs.ShowImportOptionsAsync(ImportOptionsViewModel.Plain(
                _localization,
                titleKey: "Import.Title",
                message: string.Format(_localization.Get("Import.MixedPatternMessage"), names)));
        }

        return true;
    }

    // The file holds several races and none is numbered like the day: one toggle per race, exactly one kept ticked
    // (the first by default). Null when cancelled.
    private async Task<int?> ChooseRaceAsync(IReadOnlyList<int> raceNumbers)
    {
        var options = raceNumbers
            .Select((n, i) => new ImportOption(RaceKey(n), "Import.Race.Option", isChecked: i == 0, n))
            .ToList();
        foreach (var option in options)
            option.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(ImportOption.IsChecked))
                    return;
                if (option.IsChecked)
                {
                    foreach (var other in options.Where(o => !ReferenceEquals(o, option) && o.IsChecked))
                        other.IsChecked = false;
                }
                else if (!options.Any(o => o.IsChecked))
                    option.IsChecked = true; // one race always stays chosen
            };

        var result = await _dialogs.ShowImportOptionsAsync(new ImportOptionsViewModel(
            _localization,
            titleKey: "Import.Title",
            messageKey: "Import.Race.Message",
            options: options));
        if (result is null)
            return null;
        return raceNumbers.FirstOrDefault(n => result.Get(RaceKey(n)), raceNumbers.FirstOrDefault());
    }

    private static string RaceKey(int raceNumber) => "race" + raceNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Runs the synchronous parser and wraps success/failure so it can be marshalled off the UI thread.
    private ParseOutcome Parse(string xml, int? raceNumber)
    {
        try
        {
            return ParseOutcome.Ok(_xmlParser.Parse(xml, raceNumber));
        }
        catch (IofXmlFormatException ex)
        {
            return ParseOutcome.Failed(ex.Message);
        }
    }

    private readonly struct ParseOutcome
    {
        private ParseOutcome(bool success, IofCourseData? data, string? error)
        {
            Success = success;
            Data = data;
            Error = error;
        }

        public bool Success { get; }
        public IofCourseData? Data { get; }
        public string? Error { get; }

        public static ParseOutcome Ok(IofCourseData data) => new(true, data, null);
        public static ParseOutcome Failed(string error) => new(false, null, error);
    }
}
