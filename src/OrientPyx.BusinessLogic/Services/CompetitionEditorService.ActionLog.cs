using System.Globalization;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

public sealed partial class CompetitionEditorService
{
    /// <summary>Rows shown at most (a few large imports would otherwise make the table huge).</summary>
    private const int MaxActionLogItems = 20_000;

    public async Task<IReadOnlyList<ActionLogItem>> GetActionLogAsync(int maxEntries, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return [];
        var path = FolderPath;
        var entries = await _files.ReadActionLogAsync(path, maxEntries, cancellationToken);
        if (entries.Count == 0)
            return [];

        var names = new Dictionary<Guid, string>();
        var dayNumbers = new Dictionary<Guid, int>();

        // Names as the log saw them first (rows deleted since are only there), then the current ones over them.
        foreach (var change in entries.SelectMany(e => e.Changes))
        {
            if (Guid.TryParse(change.Key, out var id) && OwnLabel(change) is { Length: > 0 } label)
                names[id] = label;
            if (change.Entity == nameof(EventDay) && Guid.TryParse(change.Key, out var dayId)
                && int.TryParse(Value(change, nameof(EventDay.Number)), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                dayNumbers[dayId] = n;
        }
        foreach (var p in await _eventStore.GetParticipantsAsync(path, cancellationToken))
            names[p.Id] = Join(p.Number, p.FullName);
        foreach (var g in await _eventStore.GetGroupsAsync(path, cancellationToken))
            names[g.Id] = g.Name;
        foreach (var c in await _eventStore.GetClubsAsync(path, cancellationToken))
            names[c.Id] = c.Name;
        foreach (var r in await _eventStore.GetRegionsAsync(path, cancellationToken))
            names[r.Id] = r.Name;
        foreach (var d in await _eventStore.GetDusshesAsync(path, cancellationToken))
            names[d.Id] = d.Name;
        foreach (var d in await _eventStore.GetEntryFeeDiscountsAsync(path, cancellationToken))
            names[d.Id] = d.Name;
        foreach (var d in await _eventStore.GetDaysAsync(path, cancellationToken))
            dayNumbers[d.Id] = d.Number;
        // Points rules live in app.db (or as the competition's copy): their names make «Правило очок» readable.
        foreach (var choice in await GetPointsRuleChoicesAsync(cancellationToken))
            names.TryAdd(choice.Rule.Id, choice.Rule.Name);
        var fieldLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in CustomField.SystemFields)
            fieldLabels[f.Key] = f.Label;
        foreach (var f in await _eventStore.GetCustomFieldDefsAsync(path, cancellationToken))
            fieldLabels[f.Key] = f.Label;

        var items = new List<ActionLogItem>();
        for (var i = entries.Count - 1; i >= 0 && items.Count < MaxActionLogItems; i--)
        {
            var entry = entries[i];
            var omitted = Math.Max(0, entry.Total - entry.Changes.Count);
            for (var j = 0; j < entry.Changes.Count && items.Count < MaxActionLogItems; j++)
            {
                var change = entry.Changes[j];
                var fields = Fields(change, names, dayNumbers);
                var subject = Subject(change, names, fieldLabels);
                // A settings row whose every change sits under one named item (a standing, a monitor file): that item
                // is what changed.
                if (subject.Length == 0 && CommonHead(fields) is { } head)
                {
                    subject = head;
                    fields = fields.Select(f => f with { Path = f.Path.Skip(1).ToArray() }).ToList();
                }
                items.Add(new ActionLogItem(
                    // Newest write first; inside one write its rows in their own order — so the sequence only falls.
                    Sequence: ((long)i << 20) + ((1 << 20) - 1 - j),
                    At: entry.At,
                    Origin: entry.Origin,
                    Kind: change.Kind,
                    Entity: change.Entity,
                    Subject: subject,
                    DayNumber: DayOf(change, dayNumbers),
                    Fields: fields,
                    OmittedInWrite: j == 0 ? omitted : 0,
                    BulkVerb: change.Kind == ActionLogChangeKind.Bulk ? change.Key : null));
            }
        }
        return items;
    }

    // A value of the row from wherever the log has it: new, old, or the unchanged context.
    private static string? Value(ActionLogChange change, string name) =>
        change.After.TryGetValue(name, out var a) && a is not null ? a
        : change.Before.TryGetValue(name, out var b) && b is not null ? b
        : change.Context.TryGetValue(name, out var c) ? c
        : null;

    // What the row calls itself (a participant, a group, a club…), for the rows that point at it.
    private static string? OwnLabel(ActionLogChange change) => change.Entity switch
    {
        nameof(Participant) => Join(Value(change, nameof(Participant.Number)), Value(change, nameof(Participant.FullName))),
        nameof(Group) or nameof(Club) or nameof(Region) or nameof(Dussh) or nameof(EntryFeeDiscount) or nameof(TeamRanking)
            => Value(change, "Name"),
        _ => null,
    };

    private static string Subject(ActionLogChange change, Dictionary<Guid, string> names, Dictionary<string, string> fieldLabels)
    {
        string? FieldLabel(string? key) => key is null ? null : fieldLabels.TryGetValue(key, out var label) ? label : key;
        string? Ref(string field) =>
            Guid.TryParse(Value(change, field), out var id) && names.TryGetValue(id, out var label) ? label : null;
        string? Own() => Guid.TryParse(change.Key, out var id) && names.TryGetValue(id, out var label) ? label : null;

        return change.Entity switch
        {
            nameof(Participant) => Own() ?? OwnLabel(change) ?? string.Empty,
            nameof(Group) or nameof(Club) or nameof(Region) or nameof(Dussh) or nameof(EntryFeeDiscount)
                => Own() ?? Value(change, "Name") ?? string.Empty,
            nameof(ParticipantDay) => Ref(nameof(ParticipantDay.ParticipantId)) ?? string.Empty,
            nameof(ParticipantFieldValue) => Join(
                Ref(nameof(ParticipantFieldValue.ParticipantId)) ?? ParticipantOfCompositeKey(change, names),
                FieldLabel(Value(change, nameof(ParticipantFieldValue.Key)) ?? change.Key.Split('|').Skip(1).FirstOrDefault()),
                " · "),
            nameof(ChipPriceOverride) => Value(change, nameof(ChipPriceOverride.Note)) ?? string.Empty,
            nameof(ImportMappingRow) => ImportCaptions(Value(change, nameof(ImportMappingRow.Json))),
            // Codes the UI names: the start protocol's kind, the draw page, the plugin's discipline.
            nameof(StartProtocolSettingsRow) => Value(change, nameof(StartProtocolSettingsRow.Kind)) ?? string.Empty,
            nameof(DrawSettingsRow) => Value(change, nameof(DrawSettingsRow.Kind)) ?? string.Empty,
            nameof(PluginSettingsRow) => Value(change, nameof(PluginSettingsRow.DisciplineId)) ?? string.Empty,
            nameof(ParticipantDiscount) => Join(
                Ref(nameof(ParticipantDiscount.ParticipantId)), Ref(nameof(ParticipantDiscount.DiscountId)), " · "),
            nameof(GroupDaySettings) => Ref(nameof(GroupDaySettings.GroupId)) ?? string.Empty,
            nameof(GroupCourseVariant) => Join(
                Ref(nameof(GroupCourseVariant.GroupId)), Value(change, nameof(GroupCourseVariant.Code)), " · "),
            nameof(Team) => Join(
                Ref(nameof(Team.GroupId)),
                Join(Value(change, nameof(Team.Number)), Value(change, nameof(Team.Name))), " · "),
            nameof(LegCourseAssignment) => Join(
                Ref(nameof(LegCourseAssignment.GroupId)),
                Join(Value(change, nameof(LegCourseAssignment.TeamNumber)), Value(change, nameof(LegCourseAssignment.Leg)), "."),
                " · "),
            nameof(TeamRanking) => Own() ?? Value(change, nameof(TeamRanking.Name)) ?? string.Empty,
            nameof(TeamRankingGroup) => Join(
                Ref(nameof(TeamRankingGroup.RankingId)) ?? Ref(nameof(TeamRankingGroup.TargetGroupId)),
                Ref(nameof(TeamRankingGroup.GroupId)), " · "),
            nameof(ControlPoint) => Value(change, nameof(ControlPoint.Code)) ?? string.Empty,
            nameof(RentalChip) => Value(change, nameof(RentalChip.Number)) ?? string.Empty,
            nameof(FinishReadout) => Value(change, nameof(FinishReadout.ChipNumber)) ?? string.Empty,
            nameof(CompetitionInfo) => Value(change, nameof(CompetitionInfo.Name)) ?? string.Empty,
            nameof(CustomFieldDef) => Value(change, nameof(CustomFieldDef.Label)) ?? Value(change, nameof(CustomFieldDef.Key)) ?? change.Key,
            _ => string.Empty,
        };
    }

    // An import mapping is known by the file's columns it maps: «ПІБ, Група, Чіп, …».
    private static string ImportCaptions(string? json)
    {
        if (string.IsNullOrEmpty(json) || json.EndsWith('…'))
            return string.Empty;
        var captions = ImportMapping.Parse(json).Values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.Ordinal).ToList();
        return captions.Count <= 3 ? string.Join(", ", captions) : string.Join(", ", captions.Take(3)) + ", …";
    }

    // The one named item every change of a settings row sits under, or null.
    private static string? CommonHead(List<ActionLogField> fields)
    {
        if (fields.Count == 0 || fields[0].Path is not [{ Kind: ActionLogPathKind.Name, Of: null } first, _, ..])
            return null;
        return fields.TrueForAll(f => f.Path.Count > 1 && f.Path[0] == first) ? first.Value : null;
    }

    // ParticipantFieldValue's key is (ParticipantId, Key).
    private static string? ParticipantOfCompositeKey(ActionLogChange change, Dictionary<Guid, string> names) =>
        Guid.TryParse(change.Key.Split('|')[0], out var id) && names.TryGetValue(id, out var label) ? label : null;

    private static int? DayOf(ActionLogChange change, Dictionary<Guid, int> dayNumbers)
    {
        if (change.Entity == nameof(EventDay))
        {
            if (int.TryParse(Value(change, nameof(EventDay.Number)), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                return n;
            return Guid.TryParse(change.Key, out var own) && dayNumbers.TryGetValue(own, out var number) ? number : null;
        }
        return Guid.TryParse(Value(change, "EventDayId"), out var id) && dayNumbers.TryGetValue(id, out var day) ? day : null;
    }

    // The fields worth showing: what changed (or every value of an added / deleted row), ids replaced by names. Internal
    // ids tell the user nothing: the row's own id, its day (a column of its own), service keys and any id that names
    // nothing known (a points rule, a row long gone) are left out — the whole field, not just the value.
    private static readonly HashSet<string> HiddenFields = new(StringComparer.Ordinal)
    {
        "Id", "EventDayId", "ContentKey", "HeaderSetHash", "DisciplineId",
    };

    // Service values of one table, or values its «Об'єкт» already shows.
    private static readonly HashSet<(string Entity, string Field)> HiddenEntityFields =
    [
        (nameof(CustomFieldDef), nameof(CustomFieldDef.Key)),
        (nameof(CustomFieldDef), nameof(CustomFieldDef.Source)),
        (nameof(ParticipantFieldValue), nameof(ParticipantFieldValue.Key)),
        (nameof(StartProtocolSettingsRow), nameof(StartProtocolSettingsRow.Kind)),
        (nameof(DrawSettingsRow), nameof(DrawSettingsRow.Kind)),
    ];

    private static List<ActionLogField> Fields(ActionLogChange change, Dictionary<Guid, string> names, Dictionary<Guid, int> dayNumbers)
    {
        // False when the value is an id with no name to show for it.
        bool TryReadable(string? value, out string? text)
        {
            text = value;
            if (value is null || !Guid.TryParse(value, out var id))
                return true;
            if (names.TryGetValue(id, out var label))
            {
                text = label;
                return true;
            }
            if (dayNumbers.TryGetValue(id, out var day))
            {
                text = day.ToString(CultureInfo.InvariantCulture);
                return true;
            }
            return false;
        }

        var fields = new List<ActionLogField>();
        var keys = change.Kind == ActionLogChangeKind.Deleted ? change.Before.Keys : change.After.Keys;
        foreach (var field in keys)
        {
            if (HiddenFields.Contains(field) || HiddenEntityFields.Contains((change.Entity, field)))
                continue;
            // A row's place in its list is an internal number: a move says so, an added / deleted row leaves it out.
            if (field == "Order" && change.Entity != nameof(FinishReadout))
            {
                if (change.Kind == ActionLogChangeKind.Modified)
                    fields.Add(new ActionLogField(field, null, null) { Shape = ActionLogFieldShape.Changed });
                continue;
            }
            change.Before.TryGetValue(field, out var before);
            change.After.TryGetValue(field, out var after);
            // A settings JSON: what changed inside it, value by value.
            if (ActionLogJsonDiff.Diff(field, before, after, names, dayNumbers) is { } inside)
            {
                fields.AddRange(inside);
                continue;
            }
            if (change.Entity == nameof(FinishReadout) && field == nameof(FinishReadout.PunchTimes))
            {
                // «code@ticks» tokens tell the user nothing, and an added / deleted read-out already lists its codes
                // («Відмітки»). Only an edit that moved a punch shows it: the punches that differ, as «КП час».
                if (change.Kind == ActionLogChangeKind.Modified && PunchTimeChanges(before, after) is { } moved)
                    fields.Add(new ActionLogField(field, moved.Before, moved.After));
                continue;
            }
            if (!TryReadable(before, out var beforeText) || !TryReadable(after, out var afterText))
                continue;
            fields.Add(new ActionLogField(field, beforeText, afterText));
        }
        return fields;
    }

    // The punches at the positions where two encoded punch lists differ, as «31 12:05:10, 32 12:07:44» (null for a side
    // with none there); null when the lists hold the same punches.
    private static (string? Before, string? After)? PunchTimeChanges(string? before, string? after)
    {
        var old = Results.CourseCodes.DecodePunchTimes(before);
        var now = Results.CourseCodes.DecodePunchTimes(after);
        var oldParts = new List<string>();
        var nowParts = new List<string>();
        for (var i = 0; i < Math.Max(old.Count, now.Count); i++)
        {
            var o = i < old.Count ? old[i] : null;
            var n = i < now.Count ? now[i] : null;
            if (o == n)
                continue;
            if (o is not null)
                oldParts.Add(PunchText(o));
            if (n is not null)
                nowParts.Add(PunchText(n));
        }
        if (oldParts.Count == 0 && nowParts.Count == 0)
            return null;
        return (oldParts.Count == 0 ? null : string.Join(", ", oldParts), nowParts.Count == 0 ? null : string.Join(", ", nowParts));
    }

    private static string PunchText(ChipPunch punch) =>
        punch.Time is { } time ? $"{punch.ControlCode} {time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}" : punch.ControlCode;

    private static string Join(string? first, string? second, string separator = " ")
    {
        if (string.IsNullOrWhiteSpace(first))
            return second ?? string.Empty;
        if (string.IsNullOrWhiteSpace(second))
            return first;
        return first + separator + second;
    }
}
