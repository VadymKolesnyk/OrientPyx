using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Довідка → Журнал дій»: every change made to the competition's data, newest first — who (which computer), when,
/// what (added / changed / deleted), in which table, on which row, and the values before and after
/// (<see cref="ICompetitionEditorService.GetActionLogAsync"/>, the competition folder's <c>action-log.jsonl</c>).
/// Read-only. Loaded on every open and by «Оновити»; other stations' writes reload it while shown.
/// </summary>
public sealed partial class ActionLogViewModel : PageViewModelBase
{
    /// <summary>Writes read from the end of the log.</summary>
    private const int MaxEntries = 5000;

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IBusyService _busy;
    private readonly IWorkspaceMode _mode;
    private readonly IDisciplineStrategyProvider _strategies;
    private IReadOnlyList<ActionLogItem> _items = [];

    public ActionLogViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IBusyService busy,
        ITableLayoutStore layoutStore,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        IDisciplineStrategyProvider strategies)
        : base(localization)
    {
        _strategies = strategies;
        _editor = editor;
        _session = session;
        _busy = busy;
        _mode = mode;
        LayoutStore = layoutStore;

        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsActive)
                LoadAsync().Forget();
        });
        ObserveData(bus, session, mode, Enum.GetValues<DataArea>().Where(a => a != DataArea.AppData).ToArray());
        localization.PropertyChanged += (_, _) => Rebuild();
    }

    public override string NavKey => "Nav.ActionLog";
    public override string TitleKey => "Page.ActionLog.Title";
    public override string TextKey => "Page.ActionLog.Text";

    // Lucide "history".
    public override string IconData =>
        "M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8 M3 3v5h5 M12 7v5l4 2";

    /// <summary>Persists the table's column layout. Bound by the view.</summary>
    public ITableLayoutStore LayoutStore { get; }

    public ObservableCollection<ActionLogRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    private ActionLogRowViewModel? _selectedRow;

    /// <summary>«Записів: N» or «Журнал порожній».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <inheritdoc />
    protected override Task ReloadAsync(CancellationToken cancellationToken = default) => LoadAsync();

    public async Task LoadAsync()
    {
        _items = await _busy.RunAsync(() => _editor.GetActionLogAsync(MaxEntries));
        Rebuild();
    }

    private void Rebuild()
    {
        SelectedRow = null;
        Rows.Clear();
        foreach (var item in _items)
            Rows.Add(new ActionLogRowViewModel(item, this));
        Summary = _items.Count == 0
            ? Localization.Get("ActionLog.Empty")
            : string.Format(CultureInfo.CurrentCulture, Localization.Get("ActionLog.Summary"), _items.Count);
    }

    internal string OriginText(string origin) =>
        string.Equals(origin, _mode.SelfOrigin, StringComparison.Ordinal) || origin == BusinessLogic.Services.Network.WorkspaceMode.LocalOrigin
            ? Localization.Get("ActionLog.Origin.Self")
            : origin;

    // A bulk statement says what it did: «Масове видалення», «Масове додавання», «Масова зміна».
    internal string KindText(ActionLogItem item) =>
        item.Kind == ActionLogChangeKind.Bulk && item.BulkVerb is { Length: > 0 } verb
            ? Localized($"ActionLog.Kind.Bulk.{verb}", Localization.Get("ActionLog.Kind.Bulk"))
            : Localization.Get($"ActionLog.Kind.{item.Kind}");

    // A known entity / field gets its own text; an unknown one (a new column) shows its code name.
    internal string EntityText(string entity) => Localized($"ActionLog.Entity.{entity}", entity);

    // The rows known by a code: the start protocol's kind, the draw page, the plugin's discipline.
    private static readonly Dictionary<string, string> SubjectCodes = new(StringComparer.Ordinal)
    {
        [nameof(StartProtocolSettingsRow)] = nameof(StartProtocolSettingsRow.Kind),
        [nameof(DrawSettingsRow)] = nameof(DrawSettingsRow.Kind),
        [nameof(PluginSettingsRow)] = nameof(PluginSettingsRow.DisciplineId),
    };

    internal string SubjectText(ActionLogItem item) =>
        item.Subject.Length > 0 && SubjectCodes.TryGetValue(item.Entity, out var property)
            ? CodeText(item.Entity, property, item.Subject) ?? item.Subject
            : item.Subject;

    // A field may be named for its table first («Порядок» of a read-out is its «№ зчитки»), else by its own name.
    internal string FieldText(string entity, string field) =>
        Localized($"ActionLog.Field.{entity}.{field}", Localized($"ActionLog.Field.{field}", field));

    // A change inside a settings JSON: «Групи», «день 1 › Зараховується», «Колонки › Місце › Показувати». A JSON column of
    // its own («Перезапуски», «Варіанти») leads with its name; a settings row's «Json» says nothing.
    internal string FieldLabel(string entity, ActionLogField field) =>
        field.Path.Count == 0
            ? FieldText(entity, field.Name)
            : (field.Name == "Json" ? string.Empty : FieldText(entity, field.Name) + " › ")
              + string.Join(" › ", field.Path.Select(part => part.Kind switch
              {
                  ActionLogPathKind.Property => PropertyText(entity, part.Value),
                  ActionLogPathKind.Day => string.Format(CultureInfo.CurrentCulture, Localization.Get("ActionLog.Json.Day"), part.Value),
                  ActionLogPathKind.Index => string.Format(CultureInfo.CurrentCulture, Localization.Get("ActionLog.Json.Index"), part.Value),
                  _ => part.Of is { } of ? CodeText(entity, of, part.Value) ?? part.Value : part.Value,
              }));

    // A settings property: its own text for the table, else the shared one (the JSON's «files» = «Files»); an import
    // mapping's property is the import target; a number is a relay leg (a restart).
    private string PropertyText(string entity, string property)
    {
        if (entity == nameof(ImportMappingRow))
            return Localized($"CsvImport.Field.{property}", property);
        if (property.All(char.IsAsciiDigit))
            return string.Format(CultureInfo.CurrentCulture, Localization.Get("ActionLog.Json.Leg"), property);
        var name = Pascal(property);
        return Localized($"ActionLog.Json.{entity}.{name}", Localized($"ActionLog.Json.{name}", property));
    }

    /// <summary>«Поле: було → стало» (or one value for an added / deleted row; taken out / put in for a list).</summary>
    internal string FieldLine(ActionLogItem item, ActionLogField field)
    {
        // A column is named by its own name, a value inside a JSON by the property it belongs to.
        var property = field.Path.Count == 0 ? field.Name : field.ValueOf;
        string Value(string? value) => value is null ? ValueText(value) : ValueName(item.Entity, property, value);
        string? Items(IReadOnlyList<string>? items, string? joined) =>
            items is { Count: > 0 } ? string.Join(", ", items.Select(Value)) : joined is null ? null : Value(joined);

        var text = field.Shape switch
        {
            ActionLogFieldShape.Changed => Localization.Get("ActionLog.Changed"),
            ActionLogFieldShape.Set => string.Join(" · ", new[]
            {
                Items(field.BeforeItems, field.Before) is { } removed
                    ? string.Format(CultureInfo.CurrentCulture, Localization.Get("ActionLog.Set.Removed"), removed) : null,
                Items(field.AfterItems, field.After) is { } added
                    ? string.Format(CultureInfo.CurrentCulture, Localization.Get("ActionLog.Set.Added"), added) : null,
            }.OfType<string>()),
            _ when field.BeforeItems is not null || field.AfterItems is not null =>
                $"{Items(field.BeforeItems, field.Before) ?? ValueText(null)} → {Items(field.AfterItems, field.After) ?? ValueText(null)}",
            _ => item.Kind switch
            {
                ActionLogChangeKind.Modified => $"{Value(field.Before)} → {Value(field.After)}",
                ActionLogChangeKind.Deleted => Value(field.Before),
                _ => Value(field.After),
            },
        };
        return $"{FieldLabel(item.Entity, field)}: {text}";
    }

    // A value as the pages show it: a code through the page's own text, так / ні, «—» for none.
    private string ValueName(string entity, string? property, string value) =>
        property is not null && CodeText(entity, Pascal(property), value) is { } text ? text : ValueText(value);

    /// <summary>
    /// The text of a code value — an enum (its name in a column, its number inside a settings JSON), a discipline, a
    /// result column key — in the words of the page that edits it; null when the property holds no code. Statuses stay
    /// codes, as the tables show them (DNS, MP).
    /// </summary>
    private string? CodeText(string entity, string property, string value) => (entity, property) switch
    {
        (_, "Sex") => Enum.TryParse<Sex>(value, out var sex) ? SexRules.Code(sex) : null,
        (_, "ResultStatusOverride" or "ManualStatus" or "StatusOverride")
            => Enum.TryParse<FinishStatus>(value, out var status) ? FinishStatusOptions.ShortCode(status) : null,
        (_, "DefaultDiscipline" or "DisciplineOverride" or "DisciplineId") => DisciplineText(value),
        (nameof(ControlPoint), "Type") => EnumText<ControlPointType>("ControlPoints.Type.", value),
        (_, "RankLevel") => EnumText<GroupRankLevel>("Groups.RankLevel.", value),
        (_, "RestartRanking") => EnumText<RelayRestartRanking>("Groups.Relay.RestartRanking.", value),
        (_, "CourseAssignmentMode") => EnumText<RelayCourseMode>("Groups.Relay.CourseMode.", value),
        (nameof(CustomFieldDef), "Kind") => EnumText<CustomFieldKind>("CustomFields.Kind.", value),
        (nameof(StartProtocolSettingsRow), "Kind") => EnumText<StartProtocolKind>("StartProtocols.NamePart.", value),
        (nameof(DrawSettingsRow), "Kind") => EnumText<DrawSettingsKind>("ActionLog.Value.DrawKind.", value),
        (_, "TeamBy") => EnumText<TeamBy>("TeamStandings.TeamBy.", value),
        (_, "TieBreak") => EnumText<TeamTieBreak>("TeamStandings.TieBreak.", value),
        (_, "Document") => EnumText<TeamStandingDocumentKind>("TeamStandings.Document.", value),
        (_, "Orientation") => EnumText<ProtocolOrientation>("ActionLog.Value.Orientation.", value),
        (nameof(ResultProtocolSettingsRow), "Column") => EnumText<ProtocolColumn>("Protocols.Col.", value),
        (nameof(StartProtocolSettingsRow), "Column") => EnumText<StartProtocolColumn>("StartProtocols.Col.", value),
        (nameof(SummaryProtocolSettingsRow), "Column") => EnumText<SummaryColumn>("SummaryProtocol.Col.", value),
        (nameof(StatementSettingsRow), "Column") => EnumText<StatementColumn>("Statement.Col.", value),
        (_, "Mode") => EnumText<SummaryMode>("SummaryProtocol.Mode.", value),
        (_, "SortOrder") => EnumText<StatementSortOrder>("ActionLog.Value.SortOrder.", value),
        (_, "Separation") => EnumText<DrawSeparationField>("Draw.Separation.", value),
        (nameof(DrawSettingsRow), "Method") => EnumText<DrawMethod>("ClassicDraw.Method.", value),
        (nameof(DrawSettingsRow), "Source") => EnumText<SeedSource>("Seeding.Source.", value),
        (nameof(DrawSettingsRow), "Basis") => EnumText<DrawBasis>("Seeding.Basis.", value),
        (nameof(DrawSettingsRow), "Rest") => EnumText<PursuitRestMode>("Pursuit.Rest.", value),
        (_, "Organisation") => EnumText<IofOrganisationSource>("IofExport.Organisation.", value),
        (nameof(MonitorSettingsRow) or nameof(OnlinePublishSettingsRow), "Keys" or "Key")
            => ResultColumnInfo.ByKey(value) is { } column ? Localization.Get(column.LabelKey) : null,
        _ => null,
    };

    // An enum by its name (a column) or its number (inside a JSON), through the page's text «<prefix><Name>».
    private string? EnumText<TEnum>(string prefix, string value) where TEnum : struct, Enum
    {
        var name = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? Enum.GetName(typeof(TEnum), number)
            : Enum.TryParse<TEnum>(value, out var parsed) ? parsed.ToString() : null;
        return name is null ? null : Localized(prefix + name, name);
    }

    // A discipline by its name on the «Вид змагань» lists; a missing plugin's one by its id.
    private string DisciplineText(string value)
    {
        var strategy = _strategies.For(new DisciplineId(value));
        return strategy.IsUnknown ? value : DisciplineLabels.Of(strategy, Localization);
    }

    private static string Pascal(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];

    internal string ValueText(string? value) => value switch
    {
        null or "" => "—",
        "true" => Localization.Get("ActionLog.Yes"),
        "false" => Localization.Get("ActionLog.No"),
        // A date with no time of day (a birth date, a competition day) — midnight says nothing: «2001-05-03».
        _ when MidnightDate().Match(value) is { Success: true } date => date.Groups[1].Value,
        _ => value,
    };

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})[ T]00:00:00(?:\.0+)?(?:Z|[+-]\d{2}:\d{2})?$")]
    private static partial Regex MidnightDate();

    private string Localized(string key, string fallback)
    {
        var text = Localization.Get(key);
        return text == key ? fallback : text;
    }
}

/// <summary>One row change on «Журнал дій». Read-only; the page rebuilds the rows on a language switch.</summary>
public sealed class ActionLogRowViewModel
{
    public ActionLogRowViewModel(ActionLogItem item, ActionLogViewModel page)
    {
        Item = item;
        Time = item.At.LocalDateTime.ToString("dd.MM HH:mm:ss", CultureInfo.CurrentCulture);
        TimeSort = item.Sequence;
        Origin = page.OriginText(item.Origin);
        Kind = page.KindText(item);
        Table = page.EntityText(item.Entity);
        Subject = page.SubjectText(item);
        Day = item.DayNumber?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

        IEnumerable<string> parts = item.Kind == ActionLogChangeKind.Bulk ? [] : item.Fields.Select(f => page.FieldLine(item, f));
        var details = string.Join("; ", parts);
        if (item.OmittedInWrite > 0)
        {
            var more = string.Format(CultureInfo.CurrentCulture, page.Localization.Get("ActionLog.Omitted"), item.OmittedInWrite);
            details = details.Length == 0 ? more : details + "  " + more;
        }
        Details = details;
        DetailsTip = details.Replace("; ", Environment.NewLine, StringComparison.Ordinal);
    }

    public ActionLogItem Item { get; }

    public string Time { get; }

    /// <summary>The order of the writes (newest = largest), for sorting by time.</summary>
    public long TimeSort { get; }

    public string Origin { get; }

    public string Kind { get; }

    public string Table { get; }

    public string Subject { get; }

    public string Day { get; }

    public string Details { get; }

    public string DetailsTip { get; }
}
