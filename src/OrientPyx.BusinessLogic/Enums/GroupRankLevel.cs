namespace OrientPyx.BusinessLogic.Enums;

/// <summary>
/// Which sports-rank level a group awards on a day (Додаток 90, п.6 — simplified). Picked per group and
/// stored as a string in the event database; drives which columns of the qualification table apply when
/// the awarded rank is computed.
/// </summary>
public enum GroupRankLevel
{
    /// <summary>No ranks are awarded for this group.</summary>
    None,

    /// <summary>Adult ranks (МСУ, КМСУ, I, II, III) — a distance for 16 and older (Додаток 90, умови п. 6). A runner
    /// of 18 or younger who misses III may still earn III-ю there.</summary>
    Adult,

    /// <summary>Junior ranks (I-ю, II-ю, III-ю) — МС/КМС/I are not available.</summary>
    Junior
}
