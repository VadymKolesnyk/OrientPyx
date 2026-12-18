namespace OrientPyx.BusinessLogic.Models;

/// <summary>What one recorded row change did. <see cref="Bulk"/> = a statement over many rows the log cannot itemize.</summary>
public enum ActionLogChangeKind
{
    Added,
    Modified,
    Deleted,
    Bulk,
}

/// <summary>
/// One row of the competition database changed by one committed write: the entity type name, its key, and the values
/// as invariant text — every non-empty value of an added (<see cref="After"/>) or deleted (<see cref="Before"/>) row,
/// the changed ones of a modified row, plus its unchanged identifying values (<see cref="Context"/>: foreign keys,
/// names, numbers) so the row can be named later. Long values are cut. For <see cref="ActionLogChangeKind.Bulk"/>,
/// <see cref="Key"/> is the SQL verb (INSERT / UPDATE / DELETE).
/// </summary>
public sealed class ActionLogChange
{
    public string Entity { get; set; } = string.Empty;

    public string Key { get; set; } = string.Empty;

    public ActionLogChangeKind Kind { get; set; }

    public Dictionary<string, string?> Before { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, string?> After { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, string?> Context { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// One committed write to a competition's <c>event.db</c> as the action log stores it (<c>action-log.jsonl</c> in the
/// competition folder): when, from which machine (<see cref="Origin"/> — a station's name, <c>«…·mcp»</c> for the
/// assistant, <c>local</c> for a machine outside the network mode) and the rows. <see cref="Total"/> is the number of
/// rows the write changed; only the first ones are kept in <see cref="Changes"/> for a very large write.
/// </summary>
public sealed class ActionLogEntry
{
    public DateTimeOffset At { get; set; }

    public string Origin { get; set; } = string.Empty;

    public int Total { get; set; }

    public List<ActionLogChange> Changes { get; set; } = [];
}

/// <summary>One changed field of an <see cref="ActionLogItem"/>, its values already readable (ids replaced by names).</summary>
public sealed record ActionLogField(string Name, string? Before, string? After)
{
    /// <summary>Inside a JSON value (a settings row): the way to the changed part, outermost first; empty for a column.</summary>
    public IReadOnlyList<ActionLogPathPart> Path { get; init; } = [];

    /// <summary>How <see cref="Before"/> and <see cref="After"/> read.</summary>
    public ActionLogFieldShape Shape { get; init; }

    /// <summary>Inside a JSON value: the property the values belong to (an enum number, a column key) — the UI names the
    /// values by it; null for a column (named by <see cref="Name"/>).</summary>
    public string? ValueOf { get; init; }

    /// <summary>A list's entries one by one — taken out / put in (<see cref="ActionLogFieldShape.Set"/>) or the order before
    /// / after — so the UI can name each; <see cref="Before"/> / <see cref="After"/> hold them joined.</summary>
    public IReadOnlyList<string>? BeforeItems { get; init; }

    /// <inheritdoc cref="BeforeItems"/>
    public IReadOnlyList<string>? AfterItems { get; init; }
}

/// <summary>How the values of an <see cref="ActionLogField"/> read.</summary>
public enum ActionLogFieldShape
{
    /// <summary>The value before and after.</summary>
    Value,

    /// <summary>A list as a set: <see cref="ActionLogField.Before"/> = the items taken out, <see cref="ActionLogField.After"/>
    /// = the items put in (either null).</summary>
    Set,

    /// <summary>Changed, with no value to show (a long value an older log cut).</summary>
    Changed,
}

/// <summary>What a step of an <see cref="ActionLogField.Path"/> is.</summary>
public enum ActionLogPathKind
{
    /// <summary>A property: <see cref="ActionLogPathPart.Value"/> is its code name, named by the UI.</summary>
    Property,

    /// <summary>A list item by its name (a standing, a group), or by a code the UI names (<see cref="ActionLogPathPart.Of"/>).</summary>
    Name,

    /// <summary>A list item that is a day: the value is the day's number.</summary>
    Day,

    /// <summary>A list item by its position (1-based).</summary>
    Index,
}

/// <summary>One step of an <see cref="ActionLogField.Path"/>. <see cref="Of"/>: the property whose code
/// <see cref="Value"/> is (a protocol column's number), for the UI to name it; null when the value is a name already.</summary>
public readonly record struct ActionLogPathPart(ActionLogPathKind Kind, string Value, string? Of = null);

/// <summary>
/// One row change of the action log ready to show («Довідка → Журнал дій»): ids resolved to names in
/// <see cref="Subject"/> and the field values. Texts that depend on the language (entity, field and kind names) are
/// left to the UI: <see cref="Entity"/> and <see cref="ActionLogField.Name"/> are the code names. <see cref="BulkVerb"/>: the
/// SQL verb of a <see cref="ActionLogChangeKind.Bulk"/> row (INSERT / UPDATE / DELETE).
/// </summary>
public sealed record ActionLogItem(
    long Sequence,
    DateTimeOffset At,
    string Origin,
    ActionLogChangeKind Kind,
    string Entity,
    string Subject,
    int? DayNumber,
    IReadOnlyList<ActionLogField> Fields,
    int OmittedInWrite,
    string? BulkVerb = null);
