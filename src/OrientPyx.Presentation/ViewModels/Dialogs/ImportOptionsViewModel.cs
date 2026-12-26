using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Iof;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>
/// A reusable confirmation modal for "Import from XML…" flows. It shows a title, a short message,
/// a configurable list of yes/no <see cref="ImportOption"/>s, and OK/Cancel buttons.
///
/// The set of options is passed in by the caller, so the same modal serves different imports:
/// the control-points import shows one toggle ("replace all"), while the future course/group
/// import can show two — without changing this class. Callers <c>await</c>
/// <see cref="Completion"/> to learn whether OK was pressed and how the toggles were set.
/// </summary>
public sealed partial class ImportOptionsViewModel : ObservableObject
{
    private readonly TaskCompletionSource<ImportOptionsResult?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // A pre-resolved, already-formatted message (e.g. one carrying an interpolated list); when set it is shown
    // verbatim instead of resolving MessageKey. Used by callers that need a dynamic message.
    private readonly string? _literalMessage;

    public ImportOptionsViewModel(
        ILocalizationService localization,
        string titleKey,
        string messageKey,
        IReadOnlyList<ImportOption> options,
        ImportScopeChoice? scope = null)
        : this(localization, titleKey, options, scope, messageKey: messageKey, message: null)
    {
    }

    /// <summary>Builds a plain message modal (no toggles) whose body is an already-resolved literal string —
    /// for dynamic text that cannot be a static localization key. Title still resolves from
    /// <paramref name="titleKey"/>.</summary>
    public static ImportOptionsViewModel Plain(
        ILocalizationService localization, string titleKey, string message) =>
        new(localization, titleKey, options: [], scope: null, messageKey: string.Empty, message: message);

    private ImportOptionsViewModel(
        ILocalizationService localization,
        string titleKey,
        IReadOnlyList<ImportOption> options,
        ImportScopeChoice? scope,
        string messageKey,
        string? message)
    {
        Localization = localization;
        TitleKey = titleKey;
        MessageKey = messageKey;
        _literalMessage = message;
        Options = new ObservableCollection<ImportOption>(options);
        Scope = scope;

        // Title/message use the Localization indexer in XAML; options carry dynamic keys, so they
        // resolve their own captions and we re-raise them here on a language switch.
        Localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Message));
            foreach (var option in Options)
                option.Refresh(Localization);
            Scope?.Refresh(Localization);
            IdTypes?.Refresh(Localization);
        };

        foreach (var option in Options)
            option.Refresh(Localization);
        Scope?.Refresh(Localization);
    }

    public ILocalizationService Localization { get; }

    /// <summary>
    /// Optional day-scope + link-field chooser shown above the toggles (participant imports only).
    /// Null for the plain confirm/error uses of this modal, which then hide the whole section.
    /// </summary>
    public ImportScopeChoice? Scope { get; }

    /// <summary>Whether to render the scope section (bound in XAML).</summary>
    public bool HasScope => Scope is not null;

    /// <summary>
    /// «Зіставляти учасників за: [FSOU ▾]» — shown when an IOF file gives a person ids of several issuers;
    /// null otherwise. Set by the caller before the modal opens.
    /// </summary>
    public IdTypeChoice? IdTypes
    {
        get => _idTypes;
        init
        {
            _idTypes = value;
            _idTypes?.Refresh(Localization);
        }
    }

    private readonly IdTypeChoice? _idTypes;

    public bool HasIdTypes => IdTypes is not null;

    public string TitleKey { get; }

    public string MessageKey { get; }

    public string Title => Localization.Get(TitleKey);

    public string Message => _literalMessage ?? Localization.Get(MessageKey);

    /// <summary>The toggles shown in the modal, in order. Bound to a checkbox list.</summary>
    public ObservableCollection<ImportOption> Options { get; }

    /// <summary>Completes when the user confirms (result) or cancels/closes (null).</summary>
    public Task<ImportOptionsResult?> Completion => _completion.Task;

    [RelayCommand]
    private void Confirm()
    {
        var values = Options.ToDictionary(o => o.Key, o => o.IsChecked);
        _completion.TrySetResult(new ImportOptionsResult(values, Scope?.ToScope()) { IdType = IdTypes?.SelectedType?.Type });
    }

    [RelayCommand]
    private void Cancel() => _completion.TrySetResult(null);
}

/// <summary>
/// The "import onto this day only vs all days" chooser plus, when day-only is picked, the field used
/// to link imported rows to participants already imported from other days. Shown as a two-radio group
/// with a dropdown that is enabled only while the current-day radio is selected.
/// </summary>
public sealed partial class ImportScopeChoice : ObservableObject
{
    /// <param name="currentDayNumber">The active session day number, shown in the radio caption.</param>
    public ImportScopeChoice(int currentDayNumber)
    {
        CurrentDayNumber = currentDayNumber;
        LinkFields =
        [
            new LinkFieldOption(ParticipantLinkField.FsouCode, "ParticipantsImport.Scope.LinkFsou"),
            new LinkFieldOption(ParticipantLinkField.FullName, "ParticipantsImport.Scope.LinkName")
        ];
        _selectedLinkField = LinkFields[0];

        // Which global (participant-level) fields a current-day-only import may overwrite on an athlete that
        // already exists from another day. Off by default so a day import doesn't rewrite shared details;
        // only «Оплата» is pre-ticked, since that is the one field routinely re-entered per day. In a
        // competition that charges per day the payment tick governs the same import, but the value then
        // lands on the target day's link rather than on the participant (see EventStore.ImportsPayment).
        UpdateFields =
        [
            new UpdateFieldOption(ParticipantUpdateFields.FullName, "CsvImport.Field.FullName"),
            new UpdateFieldOption(ParticipantUpdateFields.Number, "CsvImport.Field.Number"),
            new UpdateFieldOption(ParticipantUpdateFields.BirthDate, "CsvImport.Field.BirthDate"),
            new UpdateFieldOption(ParticipantUpdateFields.Team, "CsvImport.Field.Team"),
            new UpdateFieldOption(ParticipantUpdateFields.Region, "CsvImport.Field.Region"),
            new UpdateFieldOption(ParticipantUpdateFields.Club, "CsvImport.Field.Club"),
            new UpdateFieldOption(ParticipantUpdateFields.Dussh, "CsvImport.Field.Dussh"),
            new UpdateFieldOption(ParticipantUpdateFields.Rank, "CsvImport.Field.Rank"),
            new UpdateFieldOption(ParticipantUpdateFields.Coach, "CsvImport.Field.Coach"),
            new UpdateFieldOption(ParticipantUpdateFields.Representative, "CsvImport.Field.Representative"),
            new UpdateFieldOption(ParticipantUpdateFields.FsouCode, "CsvImport.Field.FsouCode"),
            new UpdateFieldOption(ParticipantUpdateFields.IsFsouMember, "CsvImport.Field.IsFsouMember"),
            new UpdateFieldOption(ParticipantUpdateFields.StartTime, "CsvImport.Field.StartTime"),
            new UpdateFieldOption(ParticipantUpdateFields.Payment, "CsvImport.Field.Payment", isChecked: true)
        ];
    }

    public int CurrentDayNumber { get; }

    public IReadOnlyList<LinkFieldOption> LinkFields { get; }

    /// <summary>
    /// The «update this global column on existing records» checklist, shown only while current-day-only is
    /// picked (the same reason the link field is). Only the ticked fields overwrite a matched athlete.
    /// </summary>
    public IReadOnlyList<UpdateFieldOption> UpdateFields { get; }

    /// <summary>True = import onto the current day only; false = onto all days per the file (default).</summary>
    [ObservableProperty]
    private bool _currentDayOnly;

    [ObservableProperty]
    private LinkFieldOption _selectedLinkField;

    // Localized captions, refreshed on language change by the owner.
    [ObservableProperty]
    private string _allDaysLabel = string.Empty;

    [ObservableProperty]
    private string _currentDayLabel = string.Empty;

    [ObservableProperty]
    private string _linkPrompt = string.Empty;

    [ObservableProperty]
    private string _updatePrompt = string.Empty;

    public void Refresh(ILocalizationService localization)
    {
        AllDaysLabel = localization.Get("ParticipantsImport.Scope.AllDays");
        CurrentDayLabel = string.Format(localization.Get("ParticipantsImport.Scope.CurrentDay"), CurrentDayNumber);
        LinkPrompt = localization.Get("ParticipantsImport.Scope.LinkPrompt");
        UpdatePrompt = localization.Get("ParticipantsImport.Scope.UpdatePrompt");
        foreach (var option in LinkFields)
            option.Refresh(localization);
        foreach (var option in UpdateFields)
            option.Refresh(localization);
    }

    /// <summary>OR-combines the ticked update-field flags (only meaningful in current-day-only mode).</summary>
    private ParticipantUpdateFields SelectedUpdateFields()
    {
        var flags = ParticipantUpdateFields.None;
        foreach (var option in UpdateFields)
            if (option.IsChecked)
                flags |= option.Field;
        return flags;
    }

    /// <summary>Builds the layer-neutral scope the import consumes.</summary>
    public ParticipantImportScope ToScope() =>
        CurrentDayOnly
            ? ParticipantImportScope.CurrentDay(CurrentDayNumber, SelectedLinkField.Field, SelectedUpdateFields())
            : ParticipantImportScope.AllDays;
}

/// <summary>One toggle in the «update this global column on existing records» checklist.</summary>
public sealed partial class UpdateFieldOption : ObservableObject
{
    public UpdateFieldOption(ParticipantUpdateFields field, string labelKey, bool isChecked = false)
    {
        Field = field;
        LabelKey = labelKey;
        _isChecked = isChecked;
    }

    public ParticipantUpdateFields Field { get; }
    public string LabelKey { get; }

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private string _label = string.Empty;

    public void Refresh(ILocalizationService localization) => Label = localization.Get(LabelKey);
}

/// <summary>
/// The person-id issuer the import matches by (an IOF file with several ids on a person): a dropdown of the issuers
/// («без типу» for an id without one) and a line with how many persons carry each («у файлі: FSOU — 120, IOF — 98»).
/// </summary>
public sealed partial class IdTypeChoice : ObservableObject
{
    public IdTypeChoice(IReadOnlyList<IofIdTypeCount> types, string? selected = null)
    {
        Types = types.Select(t => new IdTypeOption(t.Type, t.Count)).ToList();
        _selectedType = Types.FirstOrDefault(t => string.Equals(t.Type, selected, StringComparison.OrdinalIgnoreCase))
                        ?? Types.FirstOrDefault();
    }

    public IReadOnlyList<IdTypeOption> Types { get; }

    [ObservableProperty]
    private IdTypeOption? _selectedType;

    [ObservableProperty]
    private string _prompt = string.Empty;

    [ObservableProperty]
    private string _counts = string.Empty;

    public void Refresh(ILocalizationService localization)
    {
        foreach (var type in Types)
            type.Refresh(localization);
        Prompt = localization.Get("ParticipantsImport.IdType.Prompt");
        Counts = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            localization.Get("ParticipantsImport.IdType.Counts"),
            string.Join(", ", Types.Select(t => $"{t.Label} — {t.Count}")));
    }
}

/// <summary>One entry in the id-issuer dropdown; a blank <see cref="Type"/> is an id without a type.</summary>
public sealed partial class IdTypeOption : ObservableObject
{
    public IdTypeOption(string type, int count)
    {
        Type = type;
        Count = count;
    }

    public string Type { get; }
    public int Count { get; }

    [ObservableProperty]
    private string _label = string.Empty;

    public void Refresh(ILocalizationService localization) =>
        Label = Type.Length > 0 ? Type : localization.Get("ParticipantsImport.IdType.Untyped");
}

/// <summary>One entry in the link-field dropdown.</summary>
public sealed partial class LinkFieldOption : ObservableObject
{
    public LinkFieldOption(ParticipantLinkField field, string labelKey)
    {
        Field = field;
        LabelKey = labelKey;
    }

    public ParticipantLinkField Field { get; }
    public string LabelKey { get; }

    [ObservableProperty]
    private string _label = string.Empty;

    public void Refresh(ILocalizationService localization) => Label = localization.Get(LabelKey);
}

/// <summary>One labelled toggle inside an <see cref="ImportOptionsViewModel"/>.</summary>
public sealed partial class ImportOption : ObservableObject
{
    private readonly object[] _args;

    /// <param name="key">Stable identifier used to read the value back from the result.</param>
    /// <param name="labelKey">Localization key for the checkbox caption.</param>
    /// <param name="isChecked">Initial state.</param>
    /// <param name="args">Values for the caption's <c>{0}</c>, <c>{1}</c>… placeholders (a field's name…).</param>
    public ImportOption(string key, string labelKey, bool isChecked, params object[] args)
    {
        Key = key;
        LabelKey = labelKey;
        _isChecked = isChecked;
        _args = args;
    }

    public string Key { get; }

    public string LabelKey { get; }

    [ObservableProperty]
    private bool _isChecked;

    /// <summary>Localized caption; refreshed by the owner on language change.</summary>
    [ObservableProperty]
    private string _label = string.Empty;

    /// <summary>Re-resolves <see cref="Label"/> from the current language.</summary>
    public void Refresh(ILocalizationService localization) => Label = _args.Length == 0
        ? localization.Get(LabelKey)
        : string.Format(System.Globalization.CultureInfo.CurrentCulture, localization.Get(LabelKey), _args);
}

/// <summary>The confirmed toggle values, keyed by each option's <see cref="ImportOption.Key"/>.</summary>
public sealed class ImportOptionsResult
{
    private readonly IReadOnlyDictionary<string, bool> _values;

    public ImportOptionsResult(IReadOnlyDictionary<string, bool> values, ParticipantImportScope? scope = null)
    {
        _values = values;
        Scope = scope;
    }

    /// <summary>The chosen import scope, when the modal showed a scope chooser; otherwise null.</summary>
    public ParticipantImportScope? Scope { get; }

    /// <summary>The person-id issuer chosen to match by, when the modal offered one; otherwise null.</summary>
    public string? IdType { get; init; }

    /// <summary>Reads a toggle by key; returns <paramref name="fallback"/> when it is absent.</summary>
    public bool Get(string key, bool fallback = false) =>
        _values.TryGetValue(key, out var value) ? value : fallback;
}
