namespace OrientPyx.BusinessLogic.Enums;

/// <summary>
/// A participant's sex («Стать», <see cref="Entities.Participant.Sex"/>): «Ч» / «Ж». Stored by name. A number from a file
/// (UOF <c>&lt;Pol&gt;</c> 1 / 0) becomes one only through an explicit mapping (<see cref="Models.SexRules.Parse"/>), never
/// by casting it to the enum.
/// </summary>
public enum Sex
{
    Male,
    Female
}
