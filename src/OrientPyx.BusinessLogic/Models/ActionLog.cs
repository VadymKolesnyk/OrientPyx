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
public sealed record ActionLogField(string Name, string? Before, string? After);

/// <summary>
/// One row change of the action log ready to show («Довідка → Журнал дій»): ids resolved to names in
/// <see cref="Subject"/> and the field values. Texts that depend on the language (entity, field and kind names) are
/// left to the UI: <see cref="Entity"/> and <see cref="ActionLogField.Name"/> are the code names.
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
    int OmittedInWrite);
