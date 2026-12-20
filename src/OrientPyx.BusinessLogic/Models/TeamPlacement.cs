namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// A runner's place on a team of one day — a relay team (Р-21, Р-23) or a rogaine one: the team and the leg, read
/// straight from the day link — not from the computed result — so the participant tables show and edit what is stored.
/// The team may have no number yet (an imported team numbered later) and a relay runner may have no leg («без етапу»).
/// <see cref="LegCount"/> is the team group's leg count — at least 1 in a relay group, 0 for a team without legs (rogaine);
/// <see cref="FilledLegs"/> how many of its legs have a runner.
/// </summary>
public sealed record TeamPlacement(Guid TeamId, int? TeamNumber, string TeamName, int? Leg, int LegCount)
{
    /// <summary>The leg number «100.2»; the bare team number when the runner has no leg; blank for a team without a
    /// number.</summary>
    public string Bib => Leg is { } leg
        ? TeamNumbers.Bib(TeamNumber, leg)
        : TeamNumbers.Text(TeamNumber);

    /// <summary>How many of the team's legs 1…<see cref="LegCount"/> have a runner.</summary>
    public int FilledLegs { get; init; }

    /// <summary>The team runs legs (a relay team); false for a rogaine team.</summary>
    public bool HasLegs => LegCount > 0;

    /// <summary>Some leg has nobody: the team runs «поза конкурсом» until every leg is filled (Р-26).</summary>
    public bool IsIncomplete => HasLegs && FilledLegs < LegCount;

    /// <summary>
    /// The team's group takes its courses «за номером етапу» (<see cref="Enums.RelayCourseMode.ByBib"/>, Р-41) and the
    /// runner's leg number has no course the results can use; null when it has one, the runner has no leg, or the group
    /// takes its courses otherwise.
    /// </summary>
    public RelayLegCourseIssue? CourseIssue { get; init; }
}

/// <summary>
/// Why a relay leg «за номером етапу» runs no course: <see cref="GroupName"/> is the team's group, <see cref="Bib"/> the
/// leg number «101.2», <see cref="Detail"/> the group the course was given in (<see cref="RelayLegCourseIssueKind.OtherGroup"/>)
/// or the code no course of the group has (<see cref="RelayLegCourseIssueKind.UnknownCourse"/>).
/// </summary>
public sealed record RelayLegCourseIssue(RelayLegCourseIssueKind Kind, string GroupName, string Bib, string Detail = "");

/// <summary>What <see cref="RelayLegCourseIssue"/> found wrong with a leg number's course.</summary>
public enum RelayLegCourseIssueKind
{
    /// <summary>The team has no number, so its legs have no leg number to look the course up by.</summary>
    NoTeamNumber,

    /// <summary>No course is given to the leg number.</summary>
    NotAssigned,

    /// <summary>The leg number's course is given in another group — the results never apply it.</summary>
    OtherGroup,

    /// <summary>The leg number's course code names no course of the group.</summary>
    UnknownCourse
}

/// <summary>
/// A change to a runner's relay place typed in the participant tables. The team is <see cref="TeamId"/> when given (a
/// leg edit on the runner's own team, which may have no number), else the team numbered <see cref="TeamNumber"/>; both
/// null takes the runner off their team. <see cref="Leg"/> null keeps the leg the runner has (when it is free on the new
/// team), else the team's first free leg — like the import (Р-25). <see cref="ReplaceOccupant"/> confirms putting the
/// runner on a leg another runner holds (that runner is left without a leg).
/// </summary>
public sealed record TeamPlacementRequest(
    Guid ParticipantId, Guid DayId, int? TeamNumber, int? Leg, bool ReplaceOccupant = false, Guid? TeamId = null);

/// <summary>Which team cell of a runner's row was typed in: «Команда» (the team's name) or «Номер команди».</summary>
public enum TeamField
{
    Name,
    Number
}

/// <summary>What to do when a typed team name / number is not the runner's team and could mean two things.</summary>
public enum TeamChoice
{
    /// <summary>Find out: an edit that could change the team itself comes back as
    /// <see cref="TeamPlacementStatus.ConfirmTeamChange"/> / <see cref="TeamPlacementStatus.NumberTaken"/>.</summary>
    Ask,

    /// <summary>Change the runner's team itself — rename / renumber it for all its runners.</summary>
    ChangeTeam,

    /// <summary>Move only this runner — to the team with that name / number, created when there is none.</summary>
    MoveRunner
}

/// <summary>
/// Another group picked for a runner who is on a relay team (Р-22: on a relay day their group is the team's), after the
/// page asked: <see cref="TeamChoice.MoveRunner"/> takes only this runner off the team and into the group (they stay
/// on the day); <see cref="TeamChoice.ChangeTeam"/> moves the whole team into it — a relay group of the day only.
/// </summary>
public sealed record TeamGroupEdit(Guid ParticipantId, Guid DayId, Guid GroupId, TeamChoice Choice);

/// <summary>
/// A runner's «Команда» or «Номер команди» cell typed in the participant tables (<paramref name="Value"/> as typed;
/// blank for a cleared cell).
/// </summary>
public sealed record TeamCellEdit(
    Guid ParticipantId, Guid DayId, TeamField Field, string Value, TeamChoice Choice = TeamChoice.Ask);

/// <summary>What a <see cref="TeamPlacementRequest"/> / <see cref="TeamCellEdit"/> did, or why it did nothing.</summary>
public enum TeamPlacementStatus
{
    /// <summary>The runner is on the team and leg asked for.</summary>
    Placed,

    /// <summary>The runner moved to a leg of their own team held by a teammate; the two swapped legs.</summary>
    Swapped,

    /// <summary>The runner was taken off their team (they stay on the day, in their group).</summary>
    Released,

    /// <summary>The runner's team itself was renamed / renumbered (for all its runners).</summary>
    TeamChanged,

    /// <summary>Nothing to change (already there / not on a team).</summary>
    Unchanged,

    /// <summary>Another runner holds the leg; ask, then repeat with <see cref="TeamPlacementRequest.ReplaceOccupant"/>.</summary>
    LegTaken,

    /// <summary>The team has a runner on every leg and no leg was named.</summary>
    TeamFull,

    /// <summary>The leg is outside 1…the group's leg count.</summary>
    LegOutOfRange,

    /// <summary>No such team and no relay group on the day to create it in.</summary>
    NoRelayGroup,

    /// <summary>No such team and the runner's group is not a relay one while the day has several.</summary>
    AmbiguousGroup,

    /// <summary>Several teams of the day have that name and none is in the runner's group.</summary>
    AmbiguousTeam,

    /// <summary>The typed name / number is not a team of the day: ask whether to rename / renumber the runner's team
    /// (<see cref="TeamChoice.ChangeTeam"/>) or move the runner to a new one (<see cref="TeamChoice.MoveRunner"/>,
    /// offered when <see cref="TeamPlacementOutcome.CanMoveRunner"/>).</summary>
    ConfirmTeamChange,

    /// <summary>Another team has the typed number: ask whether to move the runner to it
    /// (<see cref="TeamChoice.MoveRunner"/>).</summary>
    NumberTaken
}

/// <summary>
/// The result of a <see cref="TeamPlacementRequest"/>: the team (number — null for a team without one — and name) and
/// leg it ended on (or was refused for), the other runner involved (the swapped teammate / the leg's holder), the
/// team's leg count, whether the team was created by this edit, the group the runner was moved to (empty when their
/// group stayed) and the runner's place now (<see cref="Place"/>, null once off a team) — so the edited row can show it
/// before the tables reload.
/// </summary>
public sealed record TeamPlacementOutcome(
    TeamPlacementStatus Status,
    int? TeamNumber = null,
    int Leg = 0,
    string OtherRunner = "",
    int LegCount = 0,
    bool TeamCreated = false,
    string MovedToGroup = "",
    TeamPlacement? Place = null,
    string TeamName = "")
{
    /// <summary>How a message names the team: «101», or its name for a team without a number.</summary>
    public string TeamLabel => TeamNumbers.Label(TeamNumber, TeamName);

    /// <summary>The other team involved (<see cref="TeamPlacementStatus.NumberTaken"/> / <see cref="TeamPlacementStatus.AmbiguousTeam"/>),
    /// as a message names it.</summary>
    public string OtherTeam { get; init; } = string.Empty;

    /// <summary>The name / number typed (<see cref="TeamPlacementStatus.ConfirmTeamChange"/>); blank for a cleared cell.</summary>
    public string NewValue { get; init; } = string.Empty;

    /// <summary>How many runners the team has (a rename / renumber reaches all of them).</summary>
    public int MemberCount { get; init; }

    /// <summary><see cref="TeamPlacementStatus.ConfirmTeamChange"/>: moving only this runner is an option too.</summary>
    public bool CanMoveRunner { get; init; }

    /// <summary>True when the stored relay places changed (the tables must reload).</summary>
    public bool Changed => Status is TeamPlacementStatus.Placed or TeamPlacementStatus.Swapped
        or TeamPlacementStatus.Released or TeamPlacementStatus.TeamChanged;
}
