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

        var items = new List<ActionLogItem>();
        for (var i = entries.Count - 1; i >= 0 && items.Count < MaxActionLogItems; i--)
        {
            var entry = entries[i];
            var omitted = Math.Max(0, entry.Total - entry.Changes.Count);
            for (var j = 0; j < entry.Changes.Count && items.Count < MaxActionLogItems; j++)
            {
                var change = entry.Changes[j];
                items.Add(new ActionLogItem(
                    // Newest write first; inside one write its rows in their own order — so the sequence only falls.
                    Sequence: ((long)i << 20) + ((1 << 20) - 1 - j),
                    At: entry.At,
                    Origin: entry.Origin,
                    Kind: change.Kind,
                    Entity: change.Entity,
                    Subject: Subject(change, names),
                    DayNumber: DayOf(change, dayNumbers),
                    Fields: Fields(change, names, dayNumbers),
                    OmittedInWrite: j == 0 ? omitted : 0));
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
        nameof(Group) or nameof(Club) or nameof(Region) or nameof(Dussh) or nameof(EntryFeeDiscount)
            => Value(change, "Name"),
        _ => null,
    };

    private static string Subject(ActionLogChange change, Dictionary<Guid, string> names)
    {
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
                Value(change, nameof(ParticipantFieldValue.Key)) ?? change.Key.Split('|').Skip(1).FirstOrDefault(),
                " · "),
            nameof(ParticipantDiscount) => Join(
                Ref(nameof(ParticipantDiscount.ParticipantId)), Ref(nameof(ParticipantDiscount.DiscountId)), " · "),
            nameof(GroupDaySettings) => Ref(nameof(GroupDaySettings.GroupId)) ?? string.Empty,
            nameof(GroupCourseVariant) => Join(
                Ref(nameof(GroupCourseVariant.GroupId)), Value(change, nameof(GroupCourseVariant.Code)), " · "),
            nameof(RelayTeam) => Join(
                Ref(nameof(RelayTeam.GroupId)),
                Join(Value(change, nameof(RelayTeam.Number)), Value(change, nameof(RelayTeam.Name))), " · "),
            nameof(LegCourseAssignment) => Join(
                Ref(nameof(LegCourseAssignment.GroupId)),
                Join(Value(change, nameof(LegCourseAssignment.TeamNumber)), Value(change, nameof(LegCourseAssignment.Leg)), "."),
                " · "),
            nameof(ControlPoint) => Value(change, nameof(ControlPoint.Code)) ?? string.Empty,
            nameof(RentalChip) => Value(change, nameof(RentalChip.Number)) ?? string.Empty,
            nameof(FinishReadout) => Value(change, nameof(FinishReadout.ChipNumber)) ?? string.Empty,
            nameof(CompetitionInfo) => Value(change, nameof(CompetitionInfo.Name)) ?? string.Empty,
            nameof(CustomFieldDef) => Value(change, nameof(CustomFieldDef.Label)) ?? Value(change, nameof(CustomFieldDef.Key)) ?? change.Key,
            _ => string.Empty,
        };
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
    private static readonly HashSet<string> HiddenFields = new(StringComparer.Ordinal) { "Id", "EventDayId", "ContentKey" };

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
            if (HiddenFields.Contains(field))
                continue;
            change.Before.TryGetValue(field, out var before);
            change.After.TryGetValue(field, out var after);
            if (!TryReadable(before, out var beforeText) || !TryReadable(after, out var afterText))
                continue;
            fields.Add(new ActionLogField(field, beforeText, afterText));
        }
        return fields;
    }

    private static string Join(string? first, string? second, string separator = " ")
    {
        if (string.IsNullOrWhiteSpace(first))
            return second ?? string.Empty;
        if (string.IsNullOrWhiteSpace(second))
            return first;
        return first + separator + second;
    }
}
