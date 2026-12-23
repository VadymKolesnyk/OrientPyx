using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>
/// The «Додаткові поля» modal: the competition's additional participant fields in a table — name, type, choice
/// options (comma-separated), origin — with add and delete (Р-13…Р-15). Edits are saved as they are made; deleting asks
/// for confirmation inline (it removes every participant's value too), and a plugin's field cannot be deleted while
/// the plugin's discipline is in use. <see cref="Changed"/> tells the caller to reload its tables.
/// </summary>
public sealed partial class CustomFieldsViewModel : ObservableObject
{
    /// <summary>
    /// The undo history the dialog's writes go to: the participants roster's («Мандатка»), whose columns these fields
    /// are. Ctrl+Z does nothing while the dialog is open; after it closes each add / edit / delete is a step there.
    /// </summary>
    private static readonly UndoHistoryKey RosterHistory = new(nameof(Pages.ParticipantsViewModel), null);

    private readonly ICompetitionEditorService _editor;
    private readonly IBusyService _busy;
    private readonly IUndoHistory? _undo;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Edits are written one after another (a later keystroke never lands before an earlier one).
    private Task _saveChain = Task.CompletedTask;

    /// <param name="undo">The undo history (null ⇒ the dialog's writes join no step).</param>
    public CustomFieldsViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        IBusyService busy,
        IUndoHistory? undo = null)
    {
        Localization = localization;
        _editor = editor;
        _busy = busy;
        _undo = undo;
        KindOptions = Enum.GetValues<CustomFieldKind>().Select(k => new FieldKindOption(k, localization)).ToList();
        Localization.PropertyChanged += (_, _) =>
        {
            foreach (var option in KindOptions)
                option.Refresh();
            foreach (var row in Rows)
                row.RefreshTexts();
            OnPropertyChanged(nameof(DeletePrompt));
        };
    }

    public ILocalizationService Localization { get; }

    public IReadOnlyList<FieldKindOption> KindOptions { get; }

    public ObservableCollection<CustomFieldRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    private CustomFieldRowViewModel? _selectedRow;

    /// <summary>True once anything was added, edited or deleted.</summary>
    public bool Changed { get; private set; }

    /// <summary>The row awaiting delete confirmation (shown as an inline prompt); null when none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingDelete), nameof(DeletePrompt))]
    private CustomFieldRowViewModel? _pendingDelete;

    public bool HasPendingDelete => PendingDelete is not null;

    public string DeletePrompt => PendingDelete is null
        ? string.Empty
        : string.Format(Localization.Get("CustomFields.DeleteConfirm"), PendingDelete.Label);

    /// <summary>A warning under the table (e.g. a plugin field that cannot be deleted); empty when none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string _warning = string.Empty;

    public bool HasWarning => Warning.Length > 0;

    /// <summary>The row just added, for the table to scroll to and focus (<c>SheetTable.AddedRow</c>).</summary>
    [ObservableProperty]
    private AddedRow? _addedRow;

    public Task Completion => _completion.Task;

    public async Task LoadAsync()
    {
        var fields = await _busy.RunAsync(() => _editor.GetCustomFieldsAsync());
        var locked = new HashSet<string>();
        foreach (var f in fields.Where(f => f.PluginId is not null))
            if (await _busy.RunAsync(() => _editor.IsCustomFieldLockedAsync(f.Key)))
                locked.Add(f.Key);

        Rows.Clear();
        // «Стать» / «№ команди» are participant columns, not additional fields: never renamed, retyped or deleted here.
        foreach (var field in fields.Where(f => !f.IsSystem))
            Rows.Add(NewRow(field, locked.Contains(field.Key)));
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        Warning = string.Empty;
        var label = UniqueLabel(Localization.Get("CustomFields.NewField"));
        var step = CaptureUndoAction(string.Format(Localization.Get("Undo.Label.AddField"), label));
        var field = await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.AddCustomFieldAsync(label, CustomFieldKind.Text, [])));
        if (field is null)
            return;
        Changed = true;
        var row = NewRow(field, locked: false);
        Rows.Add(row);
        SelectedRow = row;
        AddedRow = new AddedRow(row);
    }

    /// <summary>Asks to delete a row (the table's delete button / Delete key); confirmed inline.</summary>
    public void RequestDelete(object? row)
    {
        Warning = string.Empty;
        if (row is not CustomFieldRowViewModel field)
            return;
        if (field.IsLocked)
        {
            Warning = Localization.Get("CustomFields.PluginLocked");
            return;
        }
        PendingDelete = field;
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (PendingDelete is not { } row)
            return;
        PendingDelete = null;
        // One step: the field and every participant's value of it (the store deletes both in one save).
        var step = CaptureUndoAction(string.Format(Localization.Get("Undo.Label.DeleteField"), row.Label));
        var deleted = await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.DeleteCustomFieldAsync(row.Key)));
        if (!deleted)
        {
            Warning = Localization.Get("CustomFields.PluginLocked");
            return;
        }
        Changed = true;
        Rows.Remove(row);
    }

    [RelayCommand]
    private void CancelDelete() => PendingDelete = null;

    [RelayCommand]
    private async Task CloseAsync()
    {
        // Let edits still being written land before the page reloads.
        try
        {
            await _saveChain;
        }
        catch
        {
            // a failed save was already ignored by the row; closing must still work
        }
        _completion.TrySetResult();
    }

    private CustomFieldRowViewModel NewRow(CustomField field, bool locked) =>
        new(field, locked, KindOptions, Localization, OnRowEdited);

    // Captured at the change (one step per cell edit session — the table's own label — else per change); the write
    // waits for the ones before it, whatever their outcome.
    private void OnRowEdited(CustomFieldRowViewModel row)
    {
        var field = row.ToField();
        // A system field goes by that name: the rename is refused (the store would ignore it too).
        if (CustomField.ReservedLabels.Any(r => OrientPyx.Plugins.Sdk.Toolkit.TextKey.Same(r, field.Label)))
        {
            Warning = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Localization.Get("CustomFields.ReservedLabel"), field.Label.Trim());
            return;
        }
        Changed = true;
        var step = CaptureUndo(string.Format(Localization.Get("Undo.Label.Cell"),
            Localization.Get("Undo.Entity.CustomFieldDef"), field.Label));
        var previous = _saveChain;
        _saveChain = RunUndoAsync(step, async () =>
        {
            try
            {
                await previous;
            }
            catch
            {
                // an earlier failed save was already ignored; this one still goes
            }
            await _editor.UpdateCustomFieldAsync(field);
        });
    }

    private UndoEntry? CaptureUndo(string label) => _undo?.Capture(RosterHistory, label);

    // A button's step of its own — never joined to a cell edit still open in the dialog's table.
    private UndoEntry? CaptureUndoAction(string label)
    {
        using (UndoGesture.Begin(label))
            return CaptureUndo(label);
    }

    private Task RunUndoAsync(UndoEntry? step, Func<Task> write) => _undo is { } undo ? undo.RunAsync(step, write) : write();

    private Task<T> RunUndoAsync<T>(UndoEntry? step, Func<Task<T>> write) => _undo is { } undo ? undo.RunAsync(step, write) : write();

    private string UniqueLabel(string baseLabel)
    {
        var label = baseLabel;
        for (var i = 2; Rows.Any(r => string.Equals(r.Label, label, StringComparison.CurrentCultureIgnoreCase)); i++)
            label = $"{baseLabel} {i}";
        return label;
    }
}

/// <summary>One field in the «Додаткові поля» table. Every edit is reported to the dialog, which saves it.</summary>
public sealed partial class CustomFieldRowViewModel : ObservableObject
{
    private readonly CustomField _field;
    private readonly ILocalizationService _localization;
    private readonly Action<CustomFieldRowViewModel> _edited;
    private readonly bool _initialized;

    public CustomFieldRowViewModel(
        CustomField field,
        bool locked,
        IReadOnlyList<FieldKindOption> kindOptions,
        ILocalizationService localization,
        Action<CustomFieldRowViewModel> edited)
    {
        _field = field;
        _localization = localization;
        _edited = edited;
        IsLocked = locked;
        KindOptions = kindOptions;
        _label = field.Label;
        _selectedKind = kindOptions.First(k => k.Kind == field.Kind);
        _optionsText = ChoiceOptionsText.Format(field.Options);
        _initialized = true;
    }

    public string Key => _field.Key;

    /// <summary>True for a plugin's field whose discipline is in use (cannot be deleted, Р-15).</summary>
    public bool IsLocked { get; }

    public IReadOnlyList<FieldKindOption> KindOptions { get; }

    [ObservableProperty]
    private string _label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoice))]
    private FieldKindOption _selectedKind;

    /// <summary>The choice options as text, comma-separated: <c>Ч, Ж</c>.</summary>
    [ObservableProperty]
    private string _optionsText;

    public bool IsChoice => SelectedKind.Kind == CustomFieldKind.Choice;

    /// <summary>Who created the field: the user, or the plugin (by id).</summary>
    public string SourceText => _field.PluginId is { } plugin
        ? string.Format(_localization.Get("CustomFields.Source.Plugin"), plugin)
        : _localization.Get("CustomFields.Source.User");

    public void RefreshTexts() => OnPropertyChanged(nameof(SourceText));

    partial void OnLabelChanged(string value)
    {
        if (_initialized && value.Trim().Length > 0)
            _edited(this);
    }

    partial void OnSelectedKindChanged(FieldKindOption value)
    {
        if (_initialized)
            _edited(this);
    }

    partial void OnOptionsTextChanged(string value)
    {
        if (_initialized)
            _edited(this);
    }

    public CustomField ToField() => _field with
    {
        Label = Label.Trim().Length > 0 ? Label.Trim() : _field.Label,
        Kind = SelectedKind.Kind,
        Options = SelectedKind.Kind == CustomFieldKind.Choice ? ChoiceOptionsText.Parse(OptionsText) : []
    };
}

/// <summary>A field type in the type dropdown, with its localized name.</summary>
public sealed partial class FieldKindOption : ObservableObject
{
    private readonly ILocalizationService _localization;

    public FieldKindOption(CustomFieldKind kind, ILocalizationService localization)
    {
        Kind = kind;
        _localization = localization;
    }

    public CustomFieldKind Kind { get; }

    public string Label => _localization.Get("CustomFields.Kind." + Kind);

    public void Refresh() => OnPropertyChanged(nameof(Label));
}

/// <summary>Reads and writes choice options as a comma-separated list: <c>Ч, Ж</c> (a ';' or a new line also
/// separates; a repeat — compared via <see cref="TextKey"/> — is dropped).</summary>
internal static class ChoiceOptionsText
{
    public static string Format(IReadOnlyList<ChoiceOption> options) =>
        string.Join(", ", options.Select(o => o.Value));

    public static IReadOnlyList<ChoiceOption> Parse(string? text)
    {
        var options = new List<ChoiceOption>();
        foreach (var part in (text ?? string.Empty).Split([',', ';', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!options.Any(o => TextKey.Same(o.Value, part)))
                options.Add(new ChoiceOption(part));
        }
        return options;
    }
}
