namespace OrientPyx.BusinessLogic.Entities;

/// <summary>
/// The competition on a MOP server («Онлайн-результати → MOP»: its id, password and organisation source). One
/// competition-level row (Id = 1), JSON of <see cref="OrientPyx.BusinessLogic.Models.Mop.MopCompetitionSettings"/>.
/// </summary>
public class MopSettingsRow
{
    /// <summary>Single competition-level row (Id = 1).</summary>
    public int Id { get; set; } = 1;

    public string Json { get; set; } = string.Empty;
}
