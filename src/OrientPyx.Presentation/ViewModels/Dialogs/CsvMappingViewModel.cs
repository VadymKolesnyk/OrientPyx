using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Operations;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>
/// Modal for mapping a CSV / Excel file's columns onto our participant fields before importing. Two linked views of
/// one mapping: a row per import target (<see cref="ImportTarget"/>: the built-in fields, then the competition's
/// additional fields) with a dropdown of the file's columns, and a preview of the file's first
/// <see cref="PreviewRowCount"/> rows with a dropdown of targets above each column. «Перший рядок — заголовки колонок»
/// (<see cref="HasHeader"/>) is detected on opening (<see cref="CsvHeaderDetector"/>, or on by a remembered mapping
/// for these headers) and can be switched: off, the columns are «Колонка 1…N» (A, B… for Excel) and the first row is
/// imported too. Every switch re-runs the automatic mapping — the remembered one (with headers), else the header
/// names, then the values (<see cref="CsvContentGuesser"/>, marked «вгадано») — while the columns the user picked stay.
/// The trailing «+ Нове додаткове поле…» row turns a file column into a new additional field named after it.
/// Callers <c>await</c> <see cref="Completion"/> for the chosen mapping, or null on cancel.
/// </summary>
public sealed partial class CsvMappingViewModel : ObservableObject
{
    /// <summary>How many rows of the file the preview shows.</summary>
    public const int PreviewRowCount = 20;

    /// <summary>The help «?» of the window (a block of the participants screen's help).</summary>
    public const string HelpPrefix = "Help.Participants.CsvImport";

    // A preview cell longer than this gets its whole text as a tooltip (the cell itself is trimmed).
    private const int TipLength = 24;

    private readonly TaskCompletionSource<CsvMappingResult?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly CsvParticipantData _file;
    private readonly IReadOnlyList<ImportField> _fields;
    private readonly IReadOnlyDictionary<string, string>? _template;
    private readonly ImportGuessContext _context;
    private readonly Func<string, Task>? _showHelp;
    private readonly bool _detectedHeader;
    private IReadOnlyList<IReadOnlyList<string>> _body = [];
    private bool _syncing;

    /// <param name="file">The parsed table: its first row as <see cref="CsvParticipantData.Header"/>, the rest as rows.</param>
    /// <param name="scope">Optional day-scope + link-field chooser (null hides that section).</param>
    /// <param name="fields">The additional fields the import can fill (one mapping row each): the competition's own,
    /// then the ones switched-on plugins declare that the import would create.</param>
    /// <param name="template">The last confirmed mapping for this header set (target key → header caption); null when
    /// there is none. A remembered mapping means the first row is a header.</param>
    /// <param name="includeRelay">The day runs a relay: list the relay targets (team number / name / leg).</param>
    /// <param name="context">The competition's groups, clubs and regions, for guessing columns by their values.</param>
    /// <param name="showHelp">Opens the help for a key prefix (the «?» button); null hides nothing, the button just does nothing.</param>
    public CsvMappingViewModel(
        ILocalizationService localization,
        CsvParticipantData file,
        ImportScopeChoice? scope = null,
        IReadOnlyList<ImportField>? fields = null,
        IReadOnlyDictionary<string, string>? template = null,
        bool includeRelay = false,
        ImportGuessContext? context = null,
        Func<string, Task>? showHelp = null)
    {
        Localization = localization;
        Scope = scope;
        _file = file;
        _fields = fields ?? [];
        _template = template is { Count: > 0 } ? template : null;
        _context = context ?? ImportGuessContext.Empty;
        _showHelp = showHelp;

        // The shared column choices: a "(skip)" sentinel at index 0, then one per file column (captions set below).
        var columns = new List<CsvColumnOption> { CsvColumnOption.Skip(Localization) };
        for (var i = 0; i < file.Header.Count; i++)
            columns.Add(CsvColumnOption.ForColumn(i, string.Empty));
        Columns = columns;
        NewFieldColumns = columns;
        _newFieldColumn = columns[0];

        // One mapping row per target; the automatic mapping below picks their columns.
        var rows = ImportTarget.Builtins
            .Concat(includeRelay ? ImportTarget.Relay : [])
            .Select(t => new CsvFieldMapping(Localization, t, columns, columns[0]))
            .ToList();
        foreach (var field in _fields)
        {
            // A plugin field the competition does not have yet says whose it is (the import creates it, Р-60).
            var label = field.Exists || field.PluginName is null
                ? Pages.SystemFieldLabels.LabelOf(field.Field, Localization)
                : string.Format(CultureInfo.CurrentCulture,
                    Localization.Get("CsvImport.PluginField"), field.Field.Label, field.PluginName);
            rows.Add(new CsvFieldMapping(Localization, ImportTarget.Field(field.Key), columns, columns[0], label));
        }
        Fields = new ObservableCollection<CsvFieldMapping>(rows);
        foreach (var row in rows)
            row.Changed = OnFieldChanged;

        // The preview's column dropdowns list «-- Не імпортувати» and every mapping row.
        SkipTarget = CsvFieldMapping.SkipTarget(Localization, columns);
        TargetChoices = new ObservableCollection<CsvFieldMapping>(rows.Prepend(SkipTarget));
        PreviewColumns = columns.Skip(1)
            .Select(c => new CsvPreviewColumn(Localization, c, TargetChoices, OnPreviewPicked))
            .ToList();

        _hasHeader = _detectedHeader = _template is not null || CsvHeaderDetector.HasHeader(file.Header, file.Rows, _fields);
        ApplyHeader();

        Localization.PropertyChanged += OnLanguageChanged;
        Scope?.Refresh(Localization);
    }

    public ILocalizationService Localization { get; }

    /// <summary>Optional day-scope + link-field chooser (participant imports); null hides the section.</summary>
    public ImportScopeChoice? Scope { get; }

    /// <summary>Whether to render the scope section (bound in XAML).</summary>
    public bool HasScope => Scope is not null;

    public string Title => Localization.Get("CsvImport.Title");

    public string Message => string.Format(CultureInfo.CurrentCulture, Localization.Get("CsvImport.Message"), RowCount);

    public string ClearFirstLabel => Localization.Get("ParticipantsImport.ClearFirst");

    /// <summary>How many rows the import reads (the first row too when it is not a header).</summary>
    public int RowCount => _body.Count;

    /// <summary>The column choices shared by every field's dropdown ("(skip)" first, then file columns).</summary>
    public IReadOnlyList<CsvColumnOption> Columns { get; }

    /// <summary>One mapping row per importable field, in display order.</summary>
    public ObservableCollection<CsvFieldMapping> Fields { get; }

    /// <summary>The «-- Не імпортувати» choice of the preview's dropdowns (not a mapping row).</summary>
    public CsvFieldMapping SkipTarget { get; }

    /// <summary>The choices of each preview column's dropdown: <see cref="SkipTarget"/>, then every mapping row.</summary>
    public ObservableCollection<CsvFieldMapping> TargetChoices { get; }

    /// <summary>The preview: one column per file column (its caption, its target, its first rows).</summary>
    public IReadOnlyList<CsvPreviewColumn> PreviewColumns { get; }

    /// <summary>The numbers of the preview's rows (1…), for the leading «№» column.</summary>
    [ObservableProperty]
    private IReadOnlyList<int> _previewRowNumbers = [];

    /// <summary>«Перші 20 з 135 рядків файлу» / «Усі рядки файлу (12)».</summary>
    public string PreviewCaption => RowCount > PreviewRowCount
        ? string.Format(CultureInfo.CurrentCulture, Localization.Get("CsvImport.Preview.First"), PreviewRowCount, RowCount)
        : string.Format(CultureInfo.CurrentCulture, Localization.Get("CsvImport.Preview.All"), RowCount);

    /// <summary>«Перший рядок — заголовки колонок»: on, row 1 names the columns; off, it is a participant too.</summary>
    [ObservableProperty]
    private bool _hasHeader;

    partial void OnHasHeaderChanged(bool value)
    {
        ApplyHeader();
        OnPropertyChanged(nameof(HeaderDetectedHint));
    }

    /// <summary>«(визначено автоматично)» while the checkbox is as detected; empty once the user switched it.</summary>
    public string HeaderDetectedHint => HasHeader == _detectedHeader ? Localization.Get("CsvImport.HasHeader.Auto") : string.Empty;

    /// <summary>The choices of the «+ Нове додаткове поле…» row (same list as the field rows).</summary>
    public IReadOnlyList<CsvColumnOption> NewFieldColumns { get; }

    public string NewFieldLabel => Localization.Get("CsvImport.NewField");

    /// <summary>The column picked in the «+ Нове додаткове поле…» row: picking one adds a row for a new additional
    /// field named after the column, mapped to it, then the picker resets.</summary>
    [ObservableProperty]
    private CsvColumnOption _newFieldColumn;

    partial void OnNewFieldColumnChanged(CsvColumnOption value)
    {
        if (value is null || value.IsSkip)
            return;
        var label = value.Label.Trim();
        if (label.Length > 0 && !Fields.Any(f => f.IsNewField && string.Equals(f.Label, label, StringComparison.CurrentCultureIgnoreCase)))
        {
            var row = CsvFieldMapping.NewField(Localization, label, Columns, value);
            row.Changed = OnFieldChanged;
            Fields.Add(row);
            TargetChoices.Add(row);
            SyncPreview();
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(() => NewFieldColumn = Columns[0]);
    }

    /// <summary>Whether to wipe the participant database before importing (default off).</summary>
    [ObservableProperty]
    private bool _clearFirst;

    /// <summary>Completes with the chosen mapping on confirm, or null on cancel/close.</summary>
    public Task<CsvMappingResult?> Completion => _completion.Task;

    /// <summary>The table the import reads with the current header choice.</summary>
    public CsvParticipantData EffectiveFile => HasHeader ? _file : _file.WithoutHeader(Columns.Skip(1).Select(c => c.Label).ToList());

    [RelayCommand]
    private void Confirm()
    {
        // Collect target → column-index for every mapped row (skip the "(skip)" rows); new fields go separately —
        // the import flow creates them first and maps them under their generated key.
        var map = new Dictionary<ImportTarget, int>();
        var newFields = new List<CsvNewField>();
        foreach (var f in Fields)
        {
            if (f.SelectedColumn is not { IsSkip: false } col)
                continue;
            if (f.IsNewField)
                newFields.Add(new CsvNewField(f.Label, col.Index));
            else
                map[f.Target] = col.Index;
        }

        Close(new CsvMappingResult(map, ClearFirst, Scope?.ToScope())
        {
            NewFields = newFields,
            File = EffectiveFile,
            HasHeader = HasHeader
        });
    }

    [RelayCommand]
    private void Cancel() => Close(null);

    [RelayCommand]
    private Task ShowHelpAsync(string? prefix) => _showHelp?.Invoke(prefix ?? HelpPrefix) ?? Task.CompletedTask;

    // The dialog is done: stop listening to the (app-long) localization service so the file's rows are not kept.
    private void Close(CsvMappingResult? result)
    {
        Localization.PropertyChanged -= OnLanguageChanged;
        _completion.TrySetResult(result);
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(ClearFirstLabel));
        OnPropertyChanged(nameof(NewFieldLabel));
        OnPropertyChanged(nameof(PreviewCaption));
        OnPropertyChanged(nameof(HeaderDetectedHint));
        Columns[0].Label = Localization.Get("CsvImport.Skip");
        SkipTarget.Refresh();
        foreach (var f in Fields)
            f.Refresh();
        if (!HasHeader)
            NameColumns();
        Scope?.Refresh(Localization);
    }

    // ── Header switch ──

    // The header choice changed (or the window opened): captions, preview rows, then the automatic mapping.
    private void ApplyHeader()
    {
        if (HasHeader)
        {
            _body = _file.Rows;
            for (var i = 0; i < _file.Header.Count; i++)
                Columns[i + 1].Label = string.IsNullOrWhiteSpace(_file.Header[i]) ? ColumnName(i) : _file.Header[i].Trim();
        }
        else
        {
            _body = _file.WithoutHeader(_file.Header).Rows;
            NameColumns();
        }

        var shown = _body.Take(PreviewRowCount).ToList();
        PreviewRowNumbers = Enumerable.Range(1, shown.Count).ToList();
        foreach (var column in PreviewColumns)
            column.Cells = shown.Select(r => Cell(r, column.Option.Index)).ToList();

        AutoMap();
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(PreviewCaption));
    }

    private void NameColumns()
    {
        for (var i = 0; i < _file.Header.Count; i++)
            Columns[i + 1].Label = ColumnName(i);
    }

    // «Колонка 3» for a CSV file, «Колонка C» for an Excel sheet (by the sheet's own letters).
    private string ColumnName(int index) => string.Format(CultureInfo.CurrentCulture, Localization.Get("CsvImport.ColumnName"),
        _file.SheetFirstColumn is { } first
            ? CsvParticipantData.ColumnLetters(first + index)
            : (index + 1).ToString(CultureInfo.CurrentCulture));

    private static CsvPreviewCell Cell(IReadOnlyList<string> row, int index)
    {
        var text = index < row.Count ? row[index].Trim() : string.Empty;
        return new CsvPreviewCell(text, text.Length > TipLength ? text : null);
    }

    // Every row the user has not touched gets its automatic column: with a header the remembered mapping, else the
    // header names and then the values for the columns no name claimed; without a header the values alone.
    private void AutoMap()
    {
        var auto = Fields.Where(f => !f.IsManual && !f.IsNewField).ToList();
        var taken = Fields.Where(f => !auto.Contains(f) && f.SelectedColumn is { IsSkip: false })
            .Select(f => f.SelectedColumn.Index)
            .ToHashSet();
        var targets = auto.Select(f => f.Target).ToList();

        var map = new Dictionary<ImportTarget, int>();
        if (HasHeader && _template is not null)
        {
            foreach (var target in targets)
                if (CsvParticipantMapper.FromTemplate(target, _template, _file.Header) is var i and >= 0 && !taken.Contains(i))
                    map[target] = i;
        }
        else if (HasHeader)
        {
            foreach (var (target, i) in CsvParticipantMapper.HeaderMap(_file.Header, targets, _fields))
                if (!taken.Contains(i))
                    map[target] = i;
        }

        var guessed = new HashSet<ImportTarget>();
        if (!HasHeader || _template is null)
        {
            var guesses = CsvContentGuesser.Guess(_body, _file.Header.Count, targets.Where(t => !map.ContainsKey(t)),
                _fields, _context, [.. taken, .. map.Values]);
            foreach (var (target, i) in guesses)
            {
                map[target] = i;
                guessed.Add(target);
            }
        }

        _syncing = true;
        foreach (var row in auto)
            row.SetAuto(map.TryGetValue(row.Target, out var i) ? Columns[i + 1] : Columns[0], guessed.Contains(row.Target));
        _syncing = false;
        SyncPreview();
    }

    // ── The two views of the mapping ──

    // A mapping row's column changed: the preview follows.
    private void OnFieldChanged(CsvFieldMapping row)
    {
        if (!_syncing)
            SyncPreview();
    }

    // The user picked a target above a preview column: it takes the column (any other row on it lets go).
    private void OnPreviewPicked(CsvPreviewColumn column, CsvFieldMapping target)
    {
        _syncing = true;
        foreach (var row in Fields.Where(f => f != target && f.SelectedColumn is { IsSkip: false } s && s.Index == column.Option.Index))
            row.SelectedColumn = Columns[0];
        if (!target.IsSkipTarget)
            target.SelectedColumn = column.Option;
        _syncing = false;
        SyncPreview();
    }

    private void SyncPreview()
    {
        foreach (var column in PreviewColumns)
        {
            var row = Fields.FirstOrDefault(f => f.SelectedColumn is { IsSkip: false } s && s.Index == column.Option.Index);
            column.Show(row ?? SkipTarget, row?.IsGuessed == true);
        }
    }
}

/// <summary>One row in the mapping modal: a target caption + a chosen source column.</summary>
public sealed partial class CsvFieldMapping : ObservableObject
{
    private readonly ILocalizationService _localization;
    // The caption of an additional field (its own name, not a localization key); null for a built-in target.
    private readonly string? _fixedLabel;
    // Set while the window (not the user) picks the column.
    private bool _applying;

    public CsvFieldMapping(
        ILocalizationService localization,
        ImportTarget target,
        IReadOnlyList<CsvColumnOption> columns,
        CsvColumnOption selected,
        string? fixedLabel = null)
    {
        _localization = localization;
        Target = target;
        Columns = columns;
        _selectedColumn = selected;
        _fixedLabel = fixedLabel;
        _label = fixedLabel ?? localization.Get(LabelKey(target));
    }

    /// <summary>A row for a new additional field to create from a file column (key assigned on import).</summary>
    public static CsvFieldMapping NewField(
        ILocalizationService localization, string label, IReadOnlyList<CsvColumnOption> columns, CsvColumnOption selected) =>
        new(localization, ImportTarget.Field(string.Empty), columns, selected, label) { IsNewField = true, IsManual = true };

    /// <summary>The «-- Не імпортувати» choice above a preview column (not a mapping row).</summary>
    public static CsvFieldMapping SkipTarget(ILocalizationService localization, IReadOnlyList<CsvColumnOption> columns)
    {
        // The constructor names a row by its target's key; the skip choice has none, so its caption is set here.
        var skip = new CsvFieldMapping(localization, new ImportTarget(string.Empty), columns, columns[0]) { IsSkipTarget = true };
        skip.Refresh();
        return skip;
    }

    public ILocalizationService Localization => _localization;

    public ImportTarget Target { get; }

    /// <summary>True for a field the import will create (from «+ Нове додаткове поле…»).</summary>
    public bool IsNewField { get; private init; }

    /// <summary>True for <see cref="SkipTarget"/>.</summary>
    public bool IsSkipTarget { get; private init; }

    /// <summary>The user picked this row's column (here or above the preview): the automatic mapping leaves it be.</summary>
    public bool IsManual { get; private set; }

    /// <summary>The column was guessed from the values («вгадано» — worth a look).</summary>
    [ObservableProperty]
    private bool _isGuessed;

    /// <summary>The shared column choices (same instance list for every row).</summary>
    public IReadOnlyList<CsvColumnOption> Columns { get; }

    /// <summary>Localized field caption shown at the left of the row.</summary>
    [ObservableProperty]
    private string _label;

    /// <summary>The source column chosen for this field ("(skip)" = not imported).</summary>
    [ObservableProperty]
    private CsvColumnOption _selectedColumn;

    /// <summary>Told after every change of <see cref="SelectedColumn"/> (the window keeps the preview in step).</summary>
    internal Action<CsvFieldMapping>? Changed { get; set; }

    partial void OnSelectedColumnChanged(CsvColumnOption value)
    {
        // A combo being torn down writes null; that is nobody's choice.
        if (value is null)
            return;
        if (!_applying)
        {
            IsManual = true;
            IsGuessed = false;
        }
        Changed?.Invoke(this);
    }

    /// <summary>The window's own pick (not the user's): keeps the row automatic.</summary>
    internal void SetAuto(CsvColumnOption column, bool guessed)
    {
        _applying = true;
        SelectedColumn = column;
        IsGuessed = guessed && !column.IsSkip;
        _applying = false;
    }

    /// <summary>Re-resolves the caption on a language switch.</summary>
    public void Refresh() => Label = _fixedLabel ?? _localization.Get(IsSkipTarget ? "CsvImport.Skip" : LabelKey(Target));

    private static string LabelKey(ImportTarget target) => "CsvImport.Field." + target.Key;
}

/// <summary>One file column in the preview: its caption, the target it feeds (a dropdown) and its first rows.</summary>
public sealed partial class CsvPreviewColumn : ObservableObject
{
    private readonly Action<CsvPreviewColumn, CsvFieldMapping> _picked;
    private bool _applying;

    public CsvPreviewColumn(
        ILocalizationService localization,
        CsvColumnOption option,
        IReadOnlyList<CsvFieldMapping> targets,
        Action<CsvPreviewColumn, CsvFieldMapping> picked)
    {
        Localization = localization;
        Option = option;
        Targets = targets;
        _picked = picked;
    }

    public ILocalizationService Localization { get; }

    /// <summary>The file column (its <see cref="CsvColumnOption.Label"/> is the caption).</summary>
    public CsvColumnOption Option { get; }

    /// <summary>The dropdown's choices: «-- Не імпортувати», then every mapping row.</summary>
    public IReadOnlyList<CsvFieldMapping> Targets { get; }

    /// <summary>The column's cells in the preview's rows.</summary>
    [ObservableProperty]
    private IReadOnlyList<CsvPreviewCell> _cells = [];

    /// <summary>The target this column feeds (the skip choice when none).</summary>
    [ObservableProperty]
    private CsvFieldMapping? _selectedTarget;

    /// <summary>The column feeds a field (its header is tinted).</summary>
    [ObservableProperty]
    private bool _isMapped;

    /// <summary>The target was guessed from the values.</summary>
    [ObservableProperty]
    private bool _isGuessed;

    partial void OnSelectedTargetChanged(CsvFieldMapping? value)
    {
        if (!_applying && value is not null)
            _picked(this, value);
    }

    /// <summary>Shows the mapping's target for this column (no feedback to the mapping).</summary>
    internal void Show(CsvFieldMapping target, bool guessed)
    {
        _applying = true;
        SelectedTarget = target;
        IsMapped = !target.IsSkipTarget;
        IsGuessed = guessed;
        _applying = false;
    }
}

/// <summary>A preview cell: its text and, for a long one, the whole text as a tooltip.</summary>
public sealed record CsvPreviewCell(string Text, string? Tip);

/// <summary>One choice in a field's column dropdown: the "(skip)" sentinel or a specific file column. Its caption
/// changes with «Перший рядок — заголовки колонок» (a header caption or «Колонка N»).</summary>
public sealed partial class CsvColumnOption : ObservableObject
{
    private CsvColumnOption(bool isSkip, int index, string label)
    {
        IsSkip = isSkip;
        Index = index;
        _label = label;
    }

    /// <summary>True for the leading «-- Не імпортувати» sentinel.</summary>
    public bool IsSkip { get; }

    /// <summary>0-based column index in the file. Unused when <see cref="IsSkip"/>.</summary>
    public int Index { get; }

    /// <summary>Text shown in the dropdown (the column caption, or the localized skip label).</summary>
    [ObservableProperty]
    private string _label;

    public static CsvColumnOption Skip(ILocalizationService localization) =>
        new(isSkip: true, index: -1, localization.Get("CsvImport.Skip"));

    public static CsvColumnOption ForColumn(int index, string caption) =>
        new(isSkip: false, index, string.IsNullOrWhiteSpace(caption) ? $"#{index + 1}" : caption);
}

/// <summary>A new additional field the user asked to create from a file column (named after it).</summary>
public sealed record CsvNewField(string Label, int ColumnIndex);

/// <summary>
/// The confirmed CSV mapping: our target → its 0-based source column index (only mapped targets appear),
/// the new fields to create first, plus whether to clear the participant database first.
/// </summary>
public sealed class CsvMappingResult
{
    public CsvMappingResult(
        IReadOnlyDictionary<ImportTarget, int> map,
        bool clearFirst,
        ParticipantImportScope? scope = null)
    {
        Map = map;
        ClearFirst = clearFirst;
        Scope = scope;
    }

    public IReadOnlyDictionary<ImportTarget, int> Map { get; }

    /// <summary>Additional fields to create (Text) and map to their column.</summary>
    public IReadOnlyList<CsvNewField> NewFields { get; init; } = [];

    public bool ClearFirst { get; }

    /// <summary>The chosen import scope, when the modal showed a scope chooser; otherwise null.</summary>
    public ParticipantImportScope? Scope { get; }

    /// <summary>The table to import, read with the header choice (without a header its first row is data); null when
    /// the caller should use the file as parsed.</summary>
    public CsvParticipantData? File { get; init; }

    /// <summary>The file's first row was taken as its header (so the mapping is remembered for these headers).</summary>
    public bool HasHeader { get; init; } = true;
}
