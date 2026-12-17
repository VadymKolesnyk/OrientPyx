using OrientPyx.BusinessLogic.Entities;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// The values of the system fields («Стать», «№ команди», «ФСТ» — <see cref="CustomField.SystemFields"/>) as field values: they
/// live in participant columns, but every reader of additional fields (the tables, the outputs, the plugins'
/// <c>Participant.Field("gender")</c>, the import's merge) sees them as <see cref="ParticipantFieldValue"/>s.
/// </summary>
public static class SystemFieldValues
{
    /// <summary>The stored values (any stray system-key row dropped) plus one value per set system column.</summary>
    public static IReadOnlyList<ParticipantFieldValue> With(IEnumerable<ParticipantFieldValue> stored, IEnumerable<Participant> participants)
    {
        var result = stored.Where(v => !CustomField.IsSystemKey(v.Key)).ToList();
        foreach (var p in participants)
            result.AddRange(Of(p));
        return result;
    }

    /// <summary>The system-field values of one participant (none for blank columns).</summary>
    public static IEnumerable<ParticipantFieldValue> Of(Participant participant)
    {
        if (participant.Sex is { } sex)
            yield return new ParticipantFieldValue { ParticipantId = participant.Id, Key = CustomField.SexKey, Value = SexRules.Code(sex) };
        if (participant.ScoringTeamNumber is { } number)
            yield return new ParticipantFieldValue
            {
                ParticipantId = participant.Id,
                Key = CustomField.TeamNumberKey,
                Value = number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            };
        if (participant.SportsSociety.Trim() is { Length: > 0 } society)
            yield return new ParticipantFieldValue { ParticipantId = participant.Id, Key = CustomField.SportsSocietyKey, Value = society };
    }
}
