using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.Iof;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// Default <see cref="IParticipantImportFlow"/>. Parses the UOF file off the UI thread, shows the
/// shared options modal with a single "clear existing participants first" toggle, then imports under
/// the busy overlay. Mirrors <see cref="XmlImportFlow"/>.
/// </summary>
public sealed class ParticipantImportFlow : IParticipantImportFlow
{
    // Stable toggle keys shared with the modal result.
    private const string ClearParticipantsKey = "clearParticipants";
    private const string EventInfoKey = "eventInfo";

    private readonly ILocalizationService _localization;
    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IUofXmlParser _parser;
    private readonly IDialogService _dialogs;
    private readonly IBusyService _busy;
    private readonly IDisciplineStrategyProvider _strategies;

    public ParticipantImportFlow(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IUofXmlParser parser,
        IDialogService dialogs,
        IBusyService busy,
        IDisciplineStrategyProvider strategies)
    {
        _localization = localization;
        _editor = editor;
        _session = session;
        _parser = parser;
        _dialogs = dialogs;
        _busy = busy;
        _strategies = strategies;
    }

    public async Task<bool> RunAsync(string xml)
    {
        if (_session.CurrentEvent is null || string.IsNullOrWhiteSpace(xml))
            return false;

        // A course file, a class list or an organisation list: name the page that imports it.
        if (await WrongXmlFileHint.ShowAsync(xml, _localization, _dialogs, XmlImportPage.Participants))
            return false;

        // Parse up front (off the UI thread) so a malformed file is reported before the options modal.
        var outcome = await _busy.RunAsync(() => Task.FromResult(Parse(xml)));
        if (!outcome.Success)
        {
            await _dialogs.ShowImportOptionsAsync(new ImportOptionsViewModel(
                _localization,
                titleKey: "ParticipantsImport.Title",
                messageKey: "ParticipantsImport.Error",
                options: []));
            return false;
        }

        // Ask whether to wipe the participant database first (default off — keep + FOU-code merge), and
        // whether to import onto every day per the file or only the active day (with a link field). The additional
        // fields the file can fill by name (UOF <Pol> → «Стать» of a plugin, Р-59) get a checkbox each, on by default.
        var data = outcome.Data!;
        var fileFields = await _busy.RunAsync(() => _editor.GetImportFileFieldsAsync(data));
        // An IOF file's <Event> header fills what the competition has empty (name, dates, day dates) — offered, never
        // overwriting.
        var eventFill = data.Event is { } header
            ? await _busy.RunAsync(() => _editor.FillFromIofEventAsync(header, apply: false))
            : null;
        var scope = _session.CurrentDay is { } day ? new ImportScopeChoice(day.Number) : null;
        // An IOF file with persons of several ids (FSOU, IOF, Eventor…): which one to match by. An only id needs no choice.
        var idTypes = IofPersonIds.NeedsChoice(data) ? IofPersonIds.Types(data) : [];
        var dialog = new ImportOptionsViewModel(
            _localization,
            titleKey: "ParticipantsImport.Title",
            // A result list brings the runners only — say so.
            messageKey: data.SourceKind == "ResultList" ? "ParticipantsImport.Message.ResultList" : "ParticipantsImport.Message",
            options:
            [
                new ImportOption(ClearParticipantsKey, "ParticipantsImport.ClearFirst", isChecked: false),
                .. fileFields.Select(FieldOption),
                .. EventInfoOption(eventFill)
            ],
            scope: scope)
        {
            IdTypes = idTypes.Count > 1 ? new IdTypeChoice(idTypes, IofPersonIds.DefaultType(idTypes)) : null
        };

        var result = await _dialogs.ShowImportOptionsAsync(dialog);
        if (result is null)
            return false; // cancelled

        var clearFirst = result.Get(ClearParticipantsKey, fallback: false);
        var importScope = result.Scope ?? ParticipantImportScope.AllDays;
        if (result.IdType is { } idType)
            data = IofPersonIds.MatchBy(data, idType);
        data = data with
        {
            FileFieldKeys = fileFields
                .Where(f => result.Get(FieldOptionKey(f), fallback: false))
                .Select(f => f.Key)
                .ToList()
        };

        var resolved = await ImportDuplicatesStep.ResolveAsync(
            data, clearFirst, importScope, _editor, _dialogs, _busy, _localization);
        if (resolved is null)
            return false; // cancelled in the duplicates modal
        importScope = resolved;

        // All-days: confirm what the file adds / updates and which absent athletes to delete.
        var previewed = await ImportPreviewStep.ResolveAsync(
            data, clearFirst, importScope, _editor, _dialogs, _busy, _localization);
        if (previewed is null)
            return false; // cancelled in the preview modal
        (data, var finalScope, var deleteIds) = previewed.Value;

        var imported = await _busy.RunAsync(reporter =>
            _editor.ImportParticipantsAsync(data, clearFirst, finalScope, new ProgressRelay(this, reporter)));
        await ImportPreviewStep.DeleteAsync(deleteIds, _editor, _busy);
        // After the import, so the days it created get their dates too.
        if (data.Event is { } fileEvent && eventFill is { IsEmpty: false } && result.Get(EventInfoKey, fallback: false))
            await FillEventInfoAsync(fileEvent);
        await RelayImportReport.ShowAsync(imported, data, _dialogs, _localization);
        await RelayDaySwitchOffer.RunAsync(
            imported, data, finalScope, _editor, _session, _strategies, _dialogs, _busy, _localization);
        return true;
    }

    private string Format(string key, params object[] args)
        => string.Format(_localization.Get(key), args);

    // «Заповнити порожні дані змагань з файлу (назва «…»; дати 12.06.2026 – 14.06.2026; дати днів 1, 2)», when there is any.
    private IEnumerable<ImportOption> EventInfoOption(IofEventFill? fill)
    {
        if (fill is null || fill.IsEmpty)
            yield break;
        var parts = new List<string>();
        if (fill.Name is { } name)
            parts.Add(Format("ParticipantsImport.EventInfo.Name", name));
        var dates = new[] { fill.StartDate, fill.EndDate }.OfType<DateOnly>().Distinct()
            .Select(d => d.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)).ToList();
        if (dates.Count > 0)
            parts.Add(Format("ParticipantsImport.EventInfo.Dates", string.Join(" – ", dates)));
        if (fill.DayDates.Count > 0)
            parts.Add(Format("ParticipantsImport.EventInfo.Days", string.Join(", ", fill.DayDates.Select(d => d.DayNumber))));
        yield return new ImportOption(EventInfoKey, "ParticipantsImport.EventInfo", isChecked: true, string.Join("; ", parts));
    }

    // Fills the competition's empty name / dates from the file and shows them in the session (window title, day strip).
    private async Task FillEventInfoAsync(IofEventInfo header)
    {
        var filled = await _busy.RunAsync(() => _editor.FillFromIofEventAsync(header, apply: true));
        if (filled.IsEmpty)
            return;
        if (_session.CurrentEvent is { } current && (filled.Name is not null || filled.StartDate is not null || filled.EndDate is not null))
        {
            var info = await _busy.RunAsync(() => _editor.GetInfoAsync());
            _session.UpdateCurrentEvent(new EventSummary
            {
                Identifier = current.Identifier,
                Name = info?.Name ?? current.Name,
                Venue = current.Venue,
                FolderPath = current.FolderPath,
                CreatedAt = current.CreatedAt,
                DayCount = current.DayCount,
                StartDate = info?.StartDate ?? current.StartDate,
                EndDate = info?.EndDate ?? current.EndDate,
                IsHidden = current.IsHidden
            });
        }
        if (_session.CurrentDay is { } day && filled.DayDates.Any(d => d.DayNumber == day.Number))
        {
            var days = await _busy.RunAsync(() => _editor.GetDaysAsync());
            if (days.FirstOrDefault(d => d.Id == day.Id) is { } fresh)
                _session.UpdateCurrentDay(fresh);
        }
    }

    // One checkbox per additional field the file can fill: «Стать» from «Pol», and whether it is a plugin field or
    // the file's own one (IOF ua:Field) the import creates.
    private static ImportOption FieldOption(ImportFileField field) => field.Exists
        ? new ImportOption(FieldOptionKey(field), "ParticipantsImport.FileField", isChecked: true,
            field.Label, field.SourceName, field.Count)
        : field.PluginName is null
        ? new ImportOption(FieldOptionKey(field), "ParticipantsImport.FileField.Create", isChecked: true, field.Label, field.Count)
        : new ImportOption(FieldOptionKey(field), "ParticipantsImport.FileField.New", isChecked: true,
            field.Label, field.PluginName, field.SourceName, field.Count);

    private static string FieldOptionKey(ImportFileField field) => "field." + field.Key;

    /// <summary>
    /// Turns the import's layer-neutral steps into localized overlay lines. We invoke the reporter
    /// synchronously (not via <see cref="Progress{T}"/>) so ordering is preserved — the import calls
    /// us on its single worker thread and the reporter hops to the UI thread itself. The first
    /// per-row tick opens its own line; later ticks replace it in place so the counter doesn't spam
    /// a line per participant.
    /// </summary>
    private sealed class ProgressRelay : IProgress<ImportProgress>
    {
        private readonly ParticipantImportFlow _flow;
        private readonly IProgressReporter _reporter;
        private bool _counterStarted;

        public ProgressRelay(ParticipantImportFlow flow, IProgressReporter reporter)
        {
            _flow = flow;
            _reporter = reporter;
        }

        public void Report(ImportProgress p)
        {
            switch (p.Stage)
            {
                case ImportStage.Parsed:
                    _reporter.Report(_flow.Format("ParticipantsImport.Progress.Found", p.Total));
                    break;
                case ImportStage.DaysCreated:
                    _reporter.Report(_flow.Format("ParticipantsImport.Progress.DaysCreated", p.Current));
                    break;
                case ImportStage.Cleared:
                    _reporter.Report(_flow._localization.Get("ParticipantsImport.Progress.Cleared"));
                    break;
                case ImportStage.ResolvingLookups:
                    _reporter.Report(_flow._localization.Get("ParticipantsImport.Progress.Lookups"));
                    break;
                case ImportStage.Participants:
                    var line = _flow.Format("ParticipantsImport.Progress.Importing", p.Current, p.Total);
                    if (_counterStarted)
                    {
                        _reporter.ReportReplace(line);
                    }
                    else
                    {
                        _reporter.Report(line);
                        _counterStarted = true;
                    }
                    break;
                case ImportStage.Done:
                    _reporter.Report(_flow._localization.Get("ParticipantsImport.Progress.Done"));
                    break;
            }
        }
    }

    // Runs the synchronous parser and wraps success/failure so it can be marshalled off the UI thread.
    private ParseOutcome Parse(string xml)
    {
        try
        {
            return ParseOutcome.Ok(_parser.Parse(xml));
        }
        catch (UofXmlFormatException ex)
        {
            return ParseOutcome.Failed(ex.Message);
        }
    }

    private readonly struct ParseOutcome
    {
        private ParseOutcome(bool success, UofParticipantData? data, string? error)
        {
            Success = success;
            Data = data;
            Error = error;
        }

        public bool Success { get; }
        public UofParticipantData? Data { get; }
        public string? Error { get; }

        public static ParseOutcome Ok(UofParticipantData data) => new(true, data, null);
        public static ParseOutcome Failed(string error) => new(false, null, error);
    }
}
