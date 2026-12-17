namespace OrientPyx.BusinessLogic.Models;

/// <summary>The header lines of a team-standing document, already resolved (a blank typed value → the competition's own;
/// a blank title → the document's default).</summary>
public sealed record TeamStandingsHeader(
    string Subtitle,
    string CompetitionName,
    string Title,
    string DateText,
    string CompetitionType,
    string Venue);

/// <summary>The localized captions of the two team-standing documents (built in Presentation and by the assistant, so the
/// builder stays localization-free). <see cref="DayBand"/> — «День {0} ({1})» (number, date); <see cref="Day"/> —
/// «День {0}».</summary>
public sealed record TeamStandingsLabels(
    string SummaryTitle,
    string ListTitle,
    string ColSequence,
    string ColTeam,
    string ColPoints,
    string ColPlace,
    string ColMember,
    string ColYear,
    string ColTotal,
    string Day,
    string DayBand,
    string SubGroup,
    string SubPlace,
    string SubPoints,
    string TeamTotal,
    string ChiefJudge,
    string ChiefSecretary,
    string Jury,
    string FooterSoftwareName,
    string FooterGeneratedLabel,
    string FooterPageLabel);
