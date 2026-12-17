using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Entities;

/// <summary>
/// A competition-level competitor. Identity (full name, number, rank, coach, birth date) is
/// shared across every day of the competition; a participant's presence on a given day is expressed
/// by a <see cref="ParticipantDay"/> row referencing it. The number is unique per competition
/// (enforced in the service layer), and only when non-blank.
/// </summary>
public class Participant
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Full name (ПІБ); surname and given name held together in one field.</summary>
    public string FullName { get; set; } = string.Empty;

    /// <summary>Bib / start number; unique per competition when non-blank. Free text.</summary>
    public string Number { get; set; } = string.Empty;

    /// <summary>Sports rank (КМС, I, II, …). Free text for now.</summary>
    public string Rank { get; set; } = string.Empty;

    /// <summary>Coach(es); free text in a single field.</summary>
    public string Coach { get; set; } = string.Empty;

    public DateTimeOffset? BirthDate { get; set; }

    /// <summary>The region (place) this participant comes from; optional, null = none.
    /// Region is competition-level (shared across days), like the other identity fields.</summary>
    public Guid? RegionId { get; set; }

    /// <summary>The club this participant belongs to; optional, null = none. Competition-level.</summary>
    public Guid? ClubId { get; set; }

    /// <summary>The sports school (ДЮСШ) this participant attends; optional, null = none. Competition-level.</summary>
    public Guid? DusshId { get; set; }

    /// <summary>Team representative / contact (Представник). Free text.</summary>
    public string Representative { get; set; } = string.Empty;

    /// <summary>FSOU (Федерація Спортивного Орієнтування України) code. Free text.</summary>
    public string FsouCode { get; set; } = string.Empty;

    /// <summary>Whether the participant is a member of the FSOU.</summary>
    public bool IsFsouMember { get; set; }

    /// <summary>Payment note (Оплата). Free text.</summary>
    public string Payment { get; set; } = string.Empty;

    /// <summary>Free-text note about the participant (Примітка). Competition-level.</summary>
    public string Note { get; set; } = string.Empty;

    /// <summary>
    /// Team name (used by team disciplines such as rogaine); empty otherwise. Competition-level: a
    /// competitor's team is the same across every day they run, like the other identity fields.
    /// </summary>
    public string Team { get; set; } = string.Empty;

    /// <summary>
    /// Whether this participant is charged the raised (late) start-entry fee instead of their group's
    /// base fee, on every day they run. Only meaningful when the competition has
    /// <see cref="CompetitionInfo.RaisedFeeEnabled"/> turned on AND is not in per-day payment mode — in
    /// that mode the flag is per day instead (<see cref="ParticipantDay.PaysRaisedFee"/>). Defaults false.
    /// </summary>
    public bool PaysRaisedFee { get; set; }

    /// <summary>
    /// «Мандатку пройдено»: the participant has been through registration (number and chip handed out).
    /// Competition-level — a person checks in once for the whole event. Shown as a green tint on the
    /// roster's number cell; toggled with F8 / the cell menu, never by the debounced row save
    /// (<c>UpdateParticipantAsync</c> leaves it alone, like <see cref="PaysRaisedFee"/>).
    /// </summary>
    public bool CheckedIn { get; set; }

    /// <summary>
    /// «Стать» (competition-level); null = not given. Shown and edited as the system field «Стать»
    /// (<see cref="Models.CustomField.SexKey"/>, «Ч» / «Ж» — what the plugins read). A blank one is filled from the group
    /// when the participant is put into a men's / women's group (<see cref="Models.SexRules.OfGroup"/>). Never written by
    /// the debounced row save (<c>UpdateParticipantAsync</c> leaves it alone): it has its own writer.
    /// </summary>
    public Sex? Sex { get; set; }

    /// <summary>
    /// «№ команди»: the number of the participant's team in a team standing — the team is the participant's region /
    /// club / ДЮСШ plus this number («м.Київ» and «м.Київ 1» are two teams; blank is a team of its own, not № 1).
    /// Competition-level; shown and edited as the system field <see cref="Models.CustomField.TeamNumberKey"/>. Not
    /// <see cref="RelayTeam.Number"/> (a relay team on a day) nor <see cref="Team"/> (a rogaine team's name).
    /// </summary>
    public int? ScoringTeamNumber { get; set; }

    /// <summary>
    /// «ФСТ»: the participant's sports society / department (фізкультурно-спортивне товариство, відомство) as the FSOU
    /// base writes it — a code such as «О», «С», «У», «Д», «К», «Т», «ЗСУ» (UOF <c>&lt;FST&gt;</c>); blank = none. Stored as
    /// written. Competition-level; shown and edited as the system field <see cref="Models.CustomField.SportsSocietyKey"/>.
    /// Never written by the debounced row save (<c>UpdateParticipantAsync</c> leaves it alone): it has its own writer.
    /// </summary>
    public string SportsSociety { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}
