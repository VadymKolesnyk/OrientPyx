using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// Turns raw day results (<see cref="ResultProtocolData"/>) plus the user's <see cref="ResultProtocolSettings"/>
/// and the localized <see cref="ProtocolLabels"/> into a renderable <see cref="ResultProtocolDocument"/>:
/// resolves the header text (settings override, else the competition fields), maps each visible column to a
/// formatted cell, and orders each group's rows (placed finishers first by place, then the rest by name).
/// Layer-neutral — no UI, no document library — so it lives in BusinessLogic and is unit-testable.
/// </summary>
public interface IResultProtocolBuilder
{
    ResultProtocolDocument Build(ResultProtocolData data, ResultProtocolSettings settings, ProtocolLabels labels);
}

/// <summary>
/// Localized captions the protocol needs that don't come from competition data: the default title, each
/// column's header text, and the section sub-caption labels (length / control-count / time-limit). Supplied
/// by the Presentation layer from <c>ILocalizationService</c> so the builder stays localization-free, and
/// the column headers honour the user's chosen column order (the builder picks the ones it emits).
/// </summary>
public sealed record ProtocolLabels(
    string DefaultTitle,
    IReadOnlyDictionary<ProtocolColumn, string> ColumnHeaders,
    string DistanceLabel,
    string ControlCountLabel,
    string TimeLimitLabel,
    string CourseSetterLabel = "",
    string ChiefJudgeLabel = "",
    string ChiefSecretaryLabel = "",
    string JuryLabel = "",
    IReadOnlyDictionary<ProtocolColumn, string>? ColumnHeadersShort = null,
    /// <summary>Caption for the rank-calc course class ("Клас дистанції").</summary>
    string CourseClassLabel = "",
    /// <summary>Caption for the rank-calc course rank ("Ранг змагань").</summary>
    string CompetitionRankLabel = "",
    /// <summary>Unit appended to the course-rank value ("балів").</summary>
    string RankPointsUnitLabel = "",
    /// <summary>The program name printed in the page footer ("П/З: OrientPyx"). Blank ⇒ no footer.</summary>
    string FooterSoftwareName = "",
    /// <summary>Caption before the footer's generation timestamp ("Згенеровано").</summary>
    string FooterGeneratedLabel = "",
    /// <summary>Caption before the footer's page number ("Сторінка").</summary>
    string FooterPageLabel = "",
    /// <summary>Relay: mark after a runner who started from a restart ("перезапуск", Р-29).</summary>
    string RelayRestartMark = "",
    /// <summary>Relay: the name cell of a leg nobody runs ("— етап не призначено").</summary>
    string RelayVacantLeg = "",
    /// <summary>Relay: the leg's named course after the runner ("дистанція {0}", Р-44).</summary>
    string RelayCourseMark = "",
    /// <summary>Relay: no course could be assigned to the leg ("дистанцію не призначено", Р-41).</summary>
    string RelayNoCourseMark = "",
    /// <summary>Resolves a localization key: the header of an extra column (§10.2) and a discipline's unranked
    /// note (Р-48). Null ⇒ the key is shown as is.</summary>
    Func<string, string>? Translate = null,
    /// <summary>Caption before the group's «віднятий час на перегонах» ("Віднято час на перегонах"). Blank ⇒ not printed.</summary>
    string NeutralLegsLabel = "",
    /// <summary>The start in a leg's text («С→31»).</summary>
    string StartMark = "",
    /// <summary>The finish in a leg's text («61→Ф»).</summary>
    string FinishMark = "",
    /// <summary>A removed leg's limit after its text: "{0}" = the time ("до {0}").</summary>
    string NeutralLimitFormat = "≤{0}",
    /// <summary>The group's climb, "{0}" = metres ("Набір висоти: {0} м"). Blank ⇒ not printed.</summary>
    string ClimbFormat = "");
