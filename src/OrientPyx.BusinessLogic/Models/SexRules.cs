using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// The rules of the participant's «Стать»: how any written value becomes one (a file, a paste, a CSV cell), the text a
/// plugin reads (<c>Participant.Field("gender")</c> = «Ч» / «Ж»), the sex a group gives a blank participant, and who
/// may run in a group (Правила, розд. VII п. 1, пп. 3: a woman may run in a men's group, a man in a women's group may not).
/// </summary>
public static class SexRules
{
    /// <summary>The stored text of a man / a woman — what the plugins and the outputs read.</summary>
    public const string MaleCode = "Ч";

    /// <summary>The stored text of a woman.</summary>
    public const string FemaleCode = "Ж";

    // The spellings a value is read from (lower case, a trailing dot dropped). The event-DB migration
    // ParticipantSexAndTeamNumber carries its own copy of these lists — it must not change after it shipped.
    private static readonly string[] MaleWords = ["ч", "чол", "чоловіча", "чоловік", "м", "m", "male", "1"];
    private static readonly string[] FemaleWords = ["ж", "жін", "жіноча", "жінка", "f", "female", "w", "0"];

    /// <summary>The sex a written value means; null for a blank or an unrecognised value.</summary>
    public static Sex? Parse(string? raw)
    {
        var value = (raw ?? string.Empty).Trim().TrimEnd('.').Trim().ToLowerInvariant();
        if (value.Length == 0)
            return null;
        if (MaleWords.Contains(value, StringComparer.Ordinal))
            return Sex.Male;
        if (FemaleWords.Contains(value, StringComparer.Ordinal))
            return Sex.Female;
        return null;
    }

    /// <summary>«Ч» / «Ж», empty for none — the field value of the system field «Стать» (<see cref="CustomField.SexKey"/>).</summary>
    public static string Code(Sex? sex) => sex switch
    {
        Sex.Male => MaleCode,
        Sex.Female => FemaleCode,
        _ => string.Empty
    };

    /// <summary>The sex a participant of a group gets when theirs is blank: a men's / women's group gives it, a mixed
    /// one or any other name gives none.</summary>
    public static Sex? Of(GroupSex? groupSex) => groupSex switch
    {
        GroupSex.Male => Sex.Male,
        GroupSex.Female => Sex.Female,
        _ => null
    };

    /// <summary>The sex the group named <paramref name="groupName"/> gives a blank participant (<see cref="Of"/>).</summary>
    public static Sex? OfGroup(string? groupName) => Of(GroupName.Parse(groupName).Sex);

    /// <summary>True only for a man in a women's group (a woman may run in a men's group).</summary>
    public static bool Violates(Sex? sex, GroupSex? groupSex) => sex == Sex.Male && groupSex == GroupSex.Female;
}
