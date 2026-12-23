using System.Globalization;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Operations;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// Default <see cref="ICsvImportFlow"/>. Reads the file off the UI thread, shows the column-mapping modal (field →
/// source column with a preview of the first rows, a header-row switch, guesses by header and by values, a
/// clear-first toggle), turns the mapped rows into the same <see cref="UofParticipantData"/> the XML import produces,
/// then runs the
/// shared import under the busy overlay. A tabular file has no per-day info, so every imported athlete
/// is put on all existing days. Mirrors <see cref="ParticipantImportFlow"/>, adding the mapping step.
/// Handles both CSV text and .xlsx workbooks — only the parse step differs.
/// </summary>
public sealed class CsvImportFlow : ICsvImportFlow
{
    private readonly ILocalizationService _localization;
    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly ICsvParser _parser;
    private readonly ISpreadsheetParser _spreadsheetParser;
    private readonly IDialogService _dialogs;
    private readonly IBusyService _busy;
    private readonly IDisciplineStrategyProvider _strategies;

    public CsvImportFlow(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        ICsvParser parser,
        ISpreadsheetParser spreadsheetParser,
        IDialogService dialogs,
        IBusyService busy,
        IDisciplineStrategyProvider strategies)
    {
        _localization = localization;
        _editor = editor;
        _session = session;
        _parser = parser;
        _spreadsheetParser = spreadsheetParser;
        _dialogs = dialogs;
        _busy = busy;
        _strategies = strategies;
    }

    public async Task<bool> RunAsync(string csv)
    {
        if (_session.CurrentEvent is null || string.IsNullOrWhiteSpace(csv))
            return false;

        // Parse up front (off the UI thread) so a malformed file is reported before the mapping modal.
        var outcome = await _busy.RunAsync(() => Task.FromResult(ParseCsv(csv)));
        return await ImportParsedAsync(outcome);
    }

    public async Task<bool> RunXlsxAsync(byte[] bytes)
    {
        if (_session.CurrentEvent is null || bytes is null || bytes.Length == 0)
            return false;

        var outcome = await _busy.RunAsync(() => Task.FromResult(ParseXlsx(bytes)));
        return await ImportParsedAsync(outcome);
    }

    // Shared tail for both entry points: validate the parse, show the mapping modal, build the data and
    // run the import. Every imported athlete is added to all existing days.
    private async Task<bool> ImportParsedAsync(ParseOutcome outcome)
    {
        if (!outcome.Success || outcome.Data!.Rows.Count == 0)
        {
            await ShowErrorAsync("CsvImport.Error");
            return false;
        }

        // A tabular file carries no day info; participants are added to all existing days, so at least one must exist.
        var days = await _busy.RunAsync(() => _editor.GetDaysAsync());
        if (days.Count == 0)
        {
            await ShowErrorAsync("CsvImport.NoDays");
            return false;
        }

        var file = outcome.Data!;
        var scope = _session.CurrentDay is { } day ? new ImportScopeChoice(day.Number) : null;
        // The additional fields the import can fill (each a mapping target — a switched-on plugin's field the
        // competition lacks included) and the mapping last confirmed for a file with the same headers (the
        // competition's own, else the app default).
        var headerHash = ImportMapping.HeaderSetHash(file.Header);
        var (fields, templateJson, relay, context) = await _busy.RunAsync(async () =>
            (await _editor.GetImportFieldsAsync(), await _editor.GetImportMappingAsync(headerHash),
             await _editor.CurrentDayHasRelayAsync(), await GuessContextAsync()));
        var template = templateJson is null ? null : ImportMapping.Parse(templateJson);
        var mapping = await _dialogs.ShowCsvMappingAsync(
            new CsvMappingViewModel(_localization, file, scope, fields, template, relay, context, ShowHelpAsync));
        if (mapping is null)
            return false; // cancelled
        // Without a header row the first row is a participant too (the window says how to read the file).
        file = mapping.File ?? file;

        // «+ Нове додаткове поле…»: create each new field (named after its column) and map it under its key.
        var map = new Dictionary<ImportTarget, int>(mapping.Map);
        foreach (var newField in mapping.NewFields)
        {
            var created = await _busy.RunAsync(() => _editor.AddCustomFieldAsync(newField.Label, CustomFieldKind.Text, []));
            if (created is not null)
                map[ImportTarget.Field(created.Key)] = newField.ColumnIndex;
        }

        // Remember this mapping for the next file with the same headers (a file without them has nothing to key it by).
        if (mapping.HasHeader)
        {
            var remembered = map
                .Where(kv => kv.Value >= 0 && kv.Value < file.Header.Count)
                .ToDictionary(kv => kv.Key.Key, kv => file.Header[kv.Value]);
            await _busy.RunAsync(() => _editor.SaveImportMappingAsync(headerHash, ImportMapping.Serialize(remembered)));
        }

        // A name is required to create a participant; without that column there is nothing to import.
        if (!map.ContainsKey(ImportTarget.FullName))
        {
            await ShowErrorAsync("CsvImport.NoName");
            return false;
        }

        var data = BuildData(file, map, days, relay);
        if (data.Participants.Count == 0)
        {
            await ShowErrorAsync("CsvImport.NoRows");
            return false;
        }

        var importScope = await ImportDuplicatesStep.ResolveAsync(
            data, mapping.ClearFirst, mapping.Scope ?? ParticipantImportScope.AllDays,
            _editor, _dialogs, _busy, _localization);
        if (importScope is null)
            return false; // cancelled in the duplicates modal

        // All-days: confirm what the file adds / updates and which absent athletes to delete.
        var previewed = await ImportPreviewStep.ResolveAsync(
            data, mapping.ClearFirst, importScope, _editor, _dialogs, _busy, _localization);
        if (previewed is null)
            return false; // cancelled in the preview modal
        (data, var finalScope, var deleteIds) = previewed.Value;

        var imported = await _busy.RunAsync(reporter =>
            _editor.ImportParticipantsAsync(data, mapping.ClearFirst, finalScope, new ProgressRelay(this, reporter)));
        await ImportPreviewStep.DeleteAsync(deleteIds, _editor, _busy);
        await RelayImportReport.ShowAsync(imported, data, _dialogs, _localization);
        await RelayDaySwitchOffer.RunAsync(
            imported, data, finalScope, _editor, _session, _strategies, _dialogs, _busy, _localization);
        return true;
    }

    // Turns the mapped CSV rows into participant data (shared with the assistant's import, CsvParticipantMapper).
    internal static UofParticipantData BuildData(
        CsvParticipantData file,
        IReadOnlyDictionary<ImportTarget, int> map,
        IReadOnlyList<EventDay> days,
        bool relay = false) =>
        CsvParticipantMapper.BuildData(file, map, days, relay);

    // The competition's names a column's values are matched against (groups, clubs, regions).
    private async Task<ImportGuessContext> GuessContextAsync() => new(
        (await _editor.GetGroupsAsync()).Select(g => g.Name).ToList(),
        (await _editor.GetClubsAsync()).Select(c => c.Name).ToList(),
        (await _editor.GetRegionsAsync()).Select(r => r.Name).ToList());

    // The window's «?»: its help shown over it (the mapping window comes back when the help closes).
    private Task ShowHelpAsync(string prefix) => _dialogs.ShowScreenHelpAsync(new ScreenHelpViewModel(_localization, prefix));

    // Reuses the import-options modal as a plain "title + message + OK" error box (no toggles).
    private Task ShowErrorAsync(string messageKey) =>
        _dialogs.ShowImportOptionsAsync(new ImportOptionsViewModel(
            _localization,
            titleKey: "CsvImport.Title",
            messageKey: messageKey,
            options: []));

    private string Format(string key, params object[] args)
        => string.Format(_localization.Get(key), args);

    // Runs the synchronous CSV parser and wraps success/failure so it can be marshalled off the UI thread.
    private ParseOutcome ParseCsv(string csv)
    {
        try
        {
            return ParseOutcome.Ok(_parser.Parse(csv));
        }
        catch (CsvFormatException)
        {
            return ParseOutcome.Failed();
        }
    }

    // Same, for an .xlsx workbook's bytes.
    private ParseOutcome ParseXlsx(byte[] bytes)
    {
        try
        {
            return ParseOutcome.Ok(_spreadsheetParser.Parse(bytes));
        }
        catch (SpreadsheetFormatException)
        {
            return ParseOutcome.Failed();
        }
    }

    private readonly struct ParseOutcome
    {
        private ParseOutcome(bool success, CsvParticipantData? data)
        {
            Success = success;
            Data = data;
        }

        public bool Success { get; }
        public CsvParticipantData? Data { get; }

        public static ParseOutcome Ok(CsvParticipantData data) => new(true, data);
        public static ParseOutcome Failed() => new(false, null);
    }

    /// <summary>
    /// Turns the import's layer-neutral steps into localized overlay lines, reusing the participant
    /// import's progress keys. Identical in spirit to <see cref="ParticipantImportFlow"/>'s relay.
    /// </summary>
    private sealed class ProgressRelay : IProgress<ImportProgress>
    {
        private readonly CsvImportFlow _flow;
        private readonly IProgressReporter _reporter;
        private bool _counterStarted;

        public ProgressRelay(CsvImportFlow flow, IProgressReporter reporter)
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
}
