using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Relay;

namespace OrientPyx.BusinessLogic.Services;

// Relay teams (Р-20…Р-26): the «Команди» page and the relay group settings.
public sealed partial class CompetitionEditorService
{
    public async Task<bool> CurrentDayHasRelayAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null || CurrentDay is null)
            return false;
        var settings = await _eventStore.GetGroupDaySettingsAsync(FolderPath, CurrentDayId, cancellationToken);
        return IsRelay(CurrentDayDefaultDiscipline) || settings.Any(s => IsRelay(s.DisciplineOverride ?? CurrentDayDefaultDiscipline));
    }

    public async Task<RelayMenuInfo> GetRelayMenuInfoAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return RelayMenuInfo.None;

        var folder = FolderPath;
        bool relay = false, numbered = false, rogaine = false;
        foreach (var day in await _eventStore.GetDaysAsync(folder, cancellationToken))
        {
            if (!relay || !rogaine)
            {
                var settings = await _eventStore.GetGroupDaySettingsAsync(folder, day.Id, cancellationToken);
                relay |= settings.Any(s => IsRelay(s.DisciplineOverride ?? day.DefaultDiscipline));
                rogaine |= settings.Any(s => IsLegless(s.DisciplineOverride ?? day.DefaultDiscipline));
            }
            if (!numbered)
                numbered = (await _eventStore.GetLegCourseAssignmentsAsync(folder, day.Id, cancellationToken))
                    .Any(a => a.CourseKey.Trim().Length > 0);
            if (relay && numbered && rogaine)
                break;
        }
        return new RelayMenuInfo(relay, numbered, rogaine);
    }

    // The numbers of the days that run at least one relay group (the day default or a group override).
    private async Task<List<int>> RelayDayNumbersAsync(CancellationToken cancellationToken)
    {
        var folder = FolderPath;
        var days = await _eventStore.GetDaysAsync(folder, cancellationToken);
        var result = new List<int>();
        foreach (var day in days)
        {
            var settings = await _eventStore.GetGroupDaySettingsAsync(folder, day.Id, cancellationToken);
            if (IsRelay(day.DefaultDiscipline) || settings.Any(s => IsRelay(s.DisciplineOverride ?? day.DefaultDiscipline)))
                result.Add(day.Number);
        }
        return result;
    }

    // The relay days of the rows a UOF file of a relay event of its own leaves open (UofParticipant.RelayOnImportedDays):
    // the target day of a current-day import; in all-days mode the days the file lists for the row, else the
    // competition's relay days, else every day. The row is entered on those days only.
    private async Task<UofParticipantData> ResolveImportedRelayDaysAsync(
        UofParticipantData data, ParticipantImportScope scope, CancellationToken cancellationToken)
    {
        if (!data.Participants.Any(p => p.RelayOnImportedDays))
            return data;

        var allDays = scope.Mode == ParticipantImportMode.AllDays;
        List<int> fallback;
        if (allDays)
        {
            fallback = await RelayDayNumbersAsync(cancellationToken);
            if (fallback.Count == 0)
                fallback = (await _eventStore.GetDaysAsync(FolderPath, cancellationToken)).Select(d => d.Number).Order().ToList();
        }
        else
        {
            fallback = [scope.TargetDayNumber];
        }

        return data with
        {
            Participants = data.Participants.Select(p =>
            {
                if (!p.RelayOnImportedDays)
                    return p;
                var days = allDays && p.DayNumbers.Count > 0 ? p.DayNumbers : fallback;
                return p with { DayNumbers = allDays ? days : p.DayNumbers, RelayDayNumbers = days };
            }).ToList()
        };
    }

    public async Task<IReadOnlyList<RelayDaySwitch>> GetRelayDaySwitchesAsync(
        UofParticipantData data, ParticipantImportScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(scope);
        if (CurrentEvent is null)
            return [];

        // The days the import put the file's relay rows on: a UOF row's relay days, a numbered row's days.
        var folder = FolderPath;
        var days = await _eventStore.GetDaysAsync(folder, cancellationToken);
        var allDays = scope.Mode == ParticipantImportMode.AllDays;
        var allNumbers = days.Select(d => d.Number).ToList();
        data = await ResolveImportedRelayDaysAsync(data, scope, cancellationToken);
        var touched = data.Participants.SelectMany(RelayDaysOf).ToHashSet();
        if (touched.Count == 0)
            return [];

        IEnumerable<int> RelayDaysOf(UofParticipant p)
        {
            if (p.RelayTeamNumber is not null)
                return !allDays ? [scope.TargetDayNumber] : p.DayNumbers.Count > 0 ? p.DayNumbers : allNumbers;
            return p.RelayTeamName.Length > 0 ? p.RelayDayNumbers.Where(d => allDays || d == scope.TargetDayNumber) : [];
        }

        var groups = (await _eventStore.GetGroupsAsync(folder, cancellationToken)).ToDictionary(g => g.Id, g => g.Name);
        var result = new List<RelayDaySwitch>();
        foreach (var day in days.Where(d => touched.Contains(d.Number)).OrderBy(d => d.Number))
        {
            if (day.IsLocked || IsRelay(day.DefaultDiscipline))
                continue;
            var settings = await _eventStore.GetGroupDaySettingsAsync(folder, day.Id, cancellationToken);
            // The day's teams outside its rogaine groups (a team of a group running a team format without legs is not a
            // sign of a relay).
            var legless = settings
                .Where(s => _strategies.For(s.DisciplineOverride ?? day.DefaultDiscipline).Competitors == CompetitorModel.Team)
                .Select(s => s.GroupId)
                .ToHashSet();
            if (!(await _eventStore.GetTeamsAsync(folder, day.Id, cancellationToken)).Any(t => !legless.Contains(t.GroupId)))
                continue;
            var kept = settings
                .Where(s => !IsRelay(s.DisciplineOverride ?? day.DefaultDiscipline))
                .Select(s => groups.GetValueOrDefault(s.GroupId, string.Empty))
                .Where(n => n.Length > 0)
                .ToList();
            result.Add(new RelayDaySwitch(day.Id, day.Number, day.DefaultDiscipline, kept));
        }
        return result;
    }

    public async Task<EventDay?> SwitchDayToRelayAsync(Guid dayId, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return null;
        var folder = FolderPath;
        var day = (await _eventStore.GetDaysAsync(folder, cancellationToken)).FirstOrDefault(d => d.Id == dayId);
        if (day is null || IsRelay(day.DefaultDiscipline))
            return day;
        await EnsureDayEditableAsync(dayId, cancellationToken);

        // Every group keeps the type it runs: one on the former day type gets it as its own first, then the day becomes
        // the relay, then a group that ran the relay by its own type follows the day.
        var former = day.DefaultDiscipline;
        var settings = await _eventStore.GetGroupDaySettingsAsync(folder, dayId, cancellationToken);
        foreach (var s in settings.Where(s => s.DisciplineOverride is null))
        {
            s.DisciplineOverride = former;
            await _eventStore.UpdateGroupDaySettingsAsync(folder, s, cancellationToken);
        }
        day.DefaultDiscipline = DisciplineId.Relay;
        await _eventStore.UpdateDayAsync(folder, day, cancellationToken);
        foreach (var s in settings.Where(s => s.DisciplineOverride == DisciplineId.Relay))
        {
            s.DisciplineOverride = null;
            await _eventStore.UpdateGroupDaySettingsAsync(folder, s, cancellationToken);
        }
        return day;
    }

    private bool IsRelay(Disciplines.DisciplineId id) =>
        _strategies.For(id).Competitors == CompetitorModel.TeamWithLegs;

    // A team format — a relay or a rogaine (a team without legs).
    private bool IsTeamFormat(Disciplines.DisciplineId id) =>
        _strategies.For(id).Competitors != CompetitorModel.Individual;

    // A team format without legs (rogaine).
    private bool IsLegless(Disciplines.DisciplineId id) =>
        _strategies.For(id).Competitors == CompetitorModel.Team;

    public async Task<TeamsData> GetTeamsDataAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null || CurrentDay is null)
            return new TeamsData([], [], []);

        var folder = FolderPath;
        var day = CurrentDay;
        var snapshot = await ReadJudgedSnapshotAsync(folder, day.Id, cancellationToken);
        var groupNames = snapshot.Groups.ToDictionary(g => g.Id, g => g.Name);

        var codesByGroup = CourseCodesByGroup(snapshot.CourseVariants);
        // The day's team groups: relay ones with their settings, rogaine ones without legs (LegCount 0).
        var groups = snapshot.GroupDaySettings
            .Where(s => IsTeamFormat(s.DisciplineOverride ?? day.DefaultDiscipline))
            .Select(s =>
            {
                var name = groupNames.TryGetValue(s.GroupId, out var n) ? n : string.Empty;
                return IsRelay(s.DisciplineOverride ?? day.DefaultDiscipline)
                    ? ToRelaySettings(s, name, codesByGroup.GetValueOrDefault(s.GroupId))
                    : new RelayGroupSettings(s.Id, s.GroupId, name, 0, null, new Dictionary<int, TimeSpan>(), s.RestartRanking);
            })
            .ToList();
        var bibCourses = snapshot.LegCourseAssignments
            .GroupBy(a => (a.TeamNumber, a.Leg))
            .ToDictionary(g => g.Key, g => g.First().CourseKey);
        var assignedSets = LegCourseSets(snapshot.LegCourseAssignments);

        var teamResults = new Dictionary<Guid, TeamDayResult>();
        await ComputeDayResultsAsync(folder, day, cancellationToken, snapshot: snapshot, teamResults: teamResults);

        var participants = snapshot.Participants.ToDictionary(p => p.Id);
        var groupById = snapshot.Groups.GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First());
        var competitionYear = await GetCompetitionStartYearAsync(folder, cancellationToken);
        var linksByTeam = snapshot.Links.Where(l => l.TeamId is not null)
            .GroupBy(l => l.TeamId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        var legCountByGroup = groups.ToDictionary(g => g.GroupId, g => g.LegCount);

        var settingsByGroup = snapshot.GroupDaySettings.GroupBy(s => s.GroupId).ToDictionary(g => g.Key, g => g.First());

        var teams = new List<TeamRow>(snapshot.Teams.Count);
        RelayUnplacedRunner Runner(ParticipantDay m) => new(m.Id, m.ParticipantId,
            participants.TryGetValue(m.ParticipantId, out var who) ? who.FullName : string.Empty, m.Chip);
        foreach (var team in snapshot.Teams)
        {
            var legCount = legCountByGroup.TryGetValue(team.GroupId, out var lc) ? lc : 1;
            var members = linksByTeam.TryGetValue(team.Id, out var ms) ? ms : [];
            if (legCount == 0)
            {
                // A rogaine team: its runners, no legs (the result is each member's — the protocols show it).
                teams.Add(new TeamRow(team.Id, team.GroupId, team.Number, team.Name, team.ClubId, team.RegionId,
                    team.OutOfCompetition, team.StatusOverride, [], null, team.CourseSet)
                {
                    HasLegs = false,
                    Members = members.OrderBy(m => m.Order).Select(Runner).ToList(),
                    TeamComposition = settingsByGroup.TryGetValue(team.GroupId, out var gs)
                        ? CompositionOf(_strategies.For(gs.DisciplineOverride ?? day.DefaultDiscipline), gs, day,
                            groupNames.GetValueOrDefault(team.GroupId), members, participants)
                        : null,
                });
                continue;
            }
            var result = teamResults.TryGetValue(team.Id, out var tr) ? tr : null;
            var maxLeg = Math.Max(legCount, members.Select(m => m.Leg ?? 0).DefaultIfEmpty(0).Max());
            var legs = new List<RelayLegRow>(maxLeg);
            for (var leg = 1; leg <= maxLeg; leg++)
            {
                var link = members.FirstOrDefault(m => m.Leg == leg);
                var person = link is not null && participants.TryGetValue(link.ParticipantId, out var p) ? p : null;
                legs.Add(new RelayLegRow(leg, link?.Id, link?.ParticipantId, person?.FullName ?? string.Empty,
                    link?.Chip ?? string.Empty, result?.Legs.FirstOrDefault(l => l.Leg == leg),
                    (team.Number is { } number ? bibCourses.GetValueOrDefault((number, leg)) : null) ?? string.Empty));
            }
            // «Без етапу»: the team's runners with no leg (an import brought more runners than legs) — to be fixed.
            var unplaced = members.Where(m => m.Leg is null)
                .OrderBy(m => m.Order)
                .Select(Runner)
                .ToList();
            teams.Add(new TeamRow(team.Id, team.GroupId, team.Number, team.Name, team.ClubId, team.RegionId,
                team.OutOfCompetition, team.StatusOverride, legs, result, team.CourseSet)
            {
                Unplaced = unplaced,
                AssignedCourseSet = team.Number is { } n && assignedSets.TryGetValue(n, out var set) ? set : string.Empty,
                NumberCourses = NumberCourses(team, snapshot.LegCourseAssignments),
                Composition = groupById.TryGetValue(team.GroupId, out var teamGroup)
                    ? RelayComposition.Check(teamGroup.Name, teamGroup.MinAgeSum, competitionYear, legs
                        .Where(l => l.ParticipantId is { } id && participants.ContainsKey(id))
                        .Select(l => participants[l.ParticipantId!.Value])
                        .Select(p => new RelayCompositionMember(p.Sex, p.BirthDate?.Year))
                        .ToList())
                    : null
            });
        }

        var clubNames = snapshot.Clubs.ToDictionary(c => c.Id, c => c.Name);
        var linkByParticipant = snapshot.Links.GroupBy(l => l.ParticipantId).ToDictionary(g => g.Key, g => g.First());
        var teamNumber = snapshot.Teams.ToDictionary(t => t.Id, t => t.Number);
        var runners = snapshot.Participants.Select(p =>
        {
            var link = linkByParticipant.TryGetValue(p.Id, out var l) ? l : null;
            var tid = link?.TeamId is { } id && teamNumber.ContainsKey(id) ? id : (Guid?)null;
            return new RelayRunner(p.Id, link?.Id, p.FullName, p.Number, p.BirthDate?.Year,
                p.ClubId is { } cid && clubNames.TryGetValue(cid, out var cn) ? cn : string.Empty,
                tid, tid is { } t ? teamNumber[t] : null, tid is null ? null : link!.Leg);
        }).ToList();

        return new TeamsData(groups, teams, runners);
    }

    // A rogaine team's composition check; the day readiness check asks the same.
    internal static TeamComposition CompositionOf(
        IDisciplineStrategy strategy, GroupDaySettings settings, EventDay day, string? groupName,
        IReadOnlyCollection<ParticipantDay> members, IReadOnlyDictionary<Guid, Participant> participants) =>
        TeamComposition.Check(strategy, groupName, settings.TimeLimitSeconds, day.Date, members
            .Where(m => !m.OutOfCompetition || members.All(x => x.OutOfCompetition))
            .Where(m => participants.ContainsKey(m.ParticipantId))
            .Select(m => participants[m.ParticipantId])
            .Select(p => new TeamCompositionMember(p.FullName.Trim(), p.Sex, p.BirthDate))
            .ToList());

    public async Task<RelayGroupSettings?> GetRelayGroupSettingsAsync(Guid groupId, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null || CurrentDay is null)
            return null;
        var settings = await _eventStore.GetGroupDaySettingsAsync(FolderPath, CurrentDayId, cancellationToken);
        var gs = settings.FirstOrDefault(s => s.GroupId == groupId);
        if (gs is null)
            return null;
        var groups = await _eventStore.GetGroupsAsync(FolderPath, cancellationToken);
        var variants = await _eventStore.GetCourseVariantsAsync(FolderPath, CurrentDayId, cancellationToken);
        return ToRelaySettings(gs, groups.FirstOrDefault(g => g.Id == groupId)?.Name ?? string.Empty,
            CourseCodesByGroup(variants).GetValueOrDefault(groupId));
    }

    public async Task SaveRelayGroupSettingsAsync(RelayGroupSettings settings, CancellationToken cancellationToken = default)
    {
        await EnsureDayEditableAsync(CurrentDayId, cancellationToken);
        var restarts = settings.RestartTimes
            .Where(kv => kv.Key >= 2 && kv.Key <= settings.LegCount)
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        await _eventStore.UpdateRelaySettingsAsync(FolderPath, settings.SettingsId, Math.Clamp(settings.LegCount, 1, 50),
            settings.MassStartTime, RelayRestartTimes.Format(restarts), settings.RestartRanking, cancellationToken);
        await _eventStore.UpdateRelayCourseSettingsAsync(FolderPath, settings.SettingsId, settings.CourseMode,
            RelayLegCourses.FormatSet(RelayLegCourses.ParseSet(settings.TeamCourseSet)), cancellationToken);
    }

    public async Task<int> CreateTeamsAsync(Guid groupId, int count, int firstNumber, CancellationToken cancellationToken = default)
    {
        if (count <= 0)
            return 0;
        var folder = FolderPath;
        var dayId = CurrentDayId;
        await EnsureDayEditableAsync(dayId, cancellationToken);

        // Numbers are unique within the day (Р-20): a taken number is skipped, the count is still honoured.
        var taken = (await _eventStore.GetTeamsAsync(folder, dayId, cancellationToken))
            .Where(t => t.Number is not null).Select(t => t.Number!.Value).ToHashSet();
        var teams = new List<Team>(count);
        for (var number = Math.Max(1, firstNumber); teams.Count < Math.Min(count, 1000); number++)
        {
            if (!taken.Add(number))
                continue;
            teams.Add(new Team { EventDayId = dayId, GroupId = groupId, Number = number });
        }
        await _eventStore.AddTeamsAsync(folder, teams, cancellationToken);
        return teams.Count;
    }

    public async Task<bool> UpdateTeamAsync(TeamEdit edit, CancellationToken cancellationToken = default)
    {
        var folder = FolderPath;
        var dayId = CurrentDayId;
        await EnsureDayEditableAsync(dayId, cancellationToken);
        var teams = await _eventStore.GetTeamsAsync(folder, dayId, cancellationToken);
        // A blank number leaves the team without one (numbers can be handed out later); a given one is unique (Р-20).
        if (edit.Number is { } number && (number <= 0 || teams.Any(t => t.Id != edit.Id && t.Number == number)))
            return false;

        await _eventStore.UpdateTeamAsync(folder, new Team
        {
            Id = edit.Id,
            EventDayId = dayId,
            GroupId = edit.GroupId,
            Number = edit.Number,
            Name = (edit.Name ?? string.Empty).Trim(),
            ClubId = edit.ClubId,
            RegionId = edit.RegionId,
            OutOfCompetition = edit.OutOfCompetition,
            StatusOverride = edit.StatusOverride,
            CourseSet = RelayLegCourses.FormatSet(RelayLegCourses.ParseSet(edit.CourseSet))
        }, cancellationToken);
        return true;
    }

    public async Task<bool> SetTeamNumbersAsync(
        IReadOnlyList<TeamNumberChange> numbers, CancellationToken cancellationToken = default)
    {
        if (numbers.Count == 0)
            return true;
        if (numbers.Any(n => n.Number is <= 0))
            return false;
        var dayId = CurrentDayId;
        await EnsureDayEditableAsync(dayId, cancellationToken);
        return await _eventStore.SetTeamNumbersAsync(FolderPath, dayId, numbers, cancellationToken);
    }

    public async Task<int> SetLegCoursesAsync(IReadOnlyList<LegCourseEntry> entries, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null || CurrentDay is null || entries.Count == 0)
            return 0;
        var dayId = CurrentDayId;
        await EnsureDayEditableAsync(dayId, cancellationToken);
        // The group is the given one, else the one of the team holding the number (none yet → the row names no group).
        var groupOfNumber = entries.All(e => e.GroupId is not null)
            ? new Dictionary<int, Guid>()
            : (await _eventStore.GetTeamsAsync(FolderPath, dayId, cancellationToken))
                .Where(t => t.Number is not null)
                .GroupBy(t => t.Number!.Value)
                .ToDictionary(g => g.Key, g => g.First().GroupId);
        var rows = entries
            .Where(e => e.TeamNumber > 0 && e.Leg >= 1)
            .Select(e => new LegCourseAssignment
            {
                EventDayId = dayId,
                GroupId = e.GroupId ?? (groupOfNumber.TryGetValue(e.TeamNumber, out var g) ? g : null),
                TeamNumber = e.TeamNumber,
                Leg = e.Leg,
                CourseKey = (e.CourseKey ?? string.Empty).Trim()
            })
            .ToList();
        await _eventStore.UpsertLegCourseAssignmentsAsync(FolderPath, dayId, rows, cancellationToken);
        return rows.Count(r => r.CourseKey.Length > 0);
    }

    // The courses assigned to each number's legs, in leg order, as a «набір на команду» («1A 2B 3A»).
    internal static Dictionary<int, string> LegCourseSets(IEnumerable<LegCourseAssignment> assignments) =>
        assignments
            .Where(a => a.CourseKey.Trim().Length > 0)
            .GroupBy(a => a.TeamNumber)
            .ToDictionary(g => g.Key, g => RelayLegCourses.FormatSet(g.OrderBy(a => a.Leg).Select(a => a.CourseKey)));

    // The named course codes of each group on the day, in their order.
    private static Dictionary<Guid, IReadOnlyList<string>> CourseCodesByGroup(IReadOnlyList<GroupCourseVariant> variants) =>
        variants.GroupBy(v => v.GroupId).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<string>)g.OrderBy(v => v.Order).Select(v => v.Code.Trim()).Where(c => c.Length > 0).ToList());

    public async Task DeleteTeamAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        await EnsureDayEditableAsync(CurrentDayId, cancellationToken);
        await _eventStore.DeleteTeamAsync(FolderPath, teamId, cancellationToken);
    }

    public async Task<bool> ReleaseTeamRunnerAsync(Guid participantId, CancellationToken cancellationToken = default)
    {
        var folder = FolderPath;
        var dayId = CurrentDayId;
        await EnsureDayEditableAsync(dayId, cancellationToken);
        var link = (await _eventStore.GetParticipantDaysAsync(folder, dayId, cancellationToken)).FirstOrDefault(l => l.ParticipantId == participantId);
        if (link is null || (link.TeamId is null && link.Leg is null))
            return false;
        return await _eventStore.ReleaseTeamRunnerAsync(folder, link.Id, cancellationToken);
    }

    public async Task<bool> AssignRelayLegAsync(Guid teamId, int leg, Guid? participantId, CancellationToken cancellationToken = default)
    {
        var folder = FolderPath;
        var dayId = CurrentDayId;
        await EnsureDayEditableAsync(dayId, cancellationToken);
        var team = (await _eventStore.GetTeamsAsync(folder, dayId, cancellationToken)).FirstOrDefault(t => t.Id == teamId);
        if (team is null || leg <= 0)
            return false;

        Guid? linkId = null;
        if (participantId is { } pid)
            // Puts the runner on the day in the team's group when they don't run it yet (one transaction, so no
            // duplicate link), else just moves their group to the team's (Р-22).
            linkId = await _eventStore.SetParticipantDayGroupAsync(folder, pid, dayId, team.GroupId, cancellationToken);
        return await _eventStore.AssignRelayLegAsync(folder, teamId, leg, linkId, cancellationToken);
    }

    // ── The participant tables' team cells: «Команда» (the team's name), «Номер команди» and — in a relay — «Етап» typed
    // on a runner's row; «Номер етапу» «100.2» is read from them. A rogaine team is a team of the day without legs.

    // The team places of the day's links (team + leg, as stored, and how many of the team's legs are filled), keyed by
    // link id; whether the day has teams at all (a team-format group or a team) and whether it runs a relay.
    private async Task<(Dictionary<Guid, TeamPlacement> ByLink, bool IsTeamDay, bool IsRelayDay)> LoadRelayPlacementsAsync(
        string folder, EventDay day, IReadOnlyList<ParticipantDay> links, CancellationToken cancellationToken)
    {
        var teams = await _eventStore.GetTeamsAsync(folder, day.Id, cancellationToken);
        var settings = await _eventStore.GetGroupDaySettingsAsync(folder, day.Id, cancellationToken);
        var isTeamDay = TeamPlacements.IsTeamDay(day, teams, settings, IsTeamFormat);
        var isRelayDay = TeamPlacements.IsRelayDay(day, teams, settings, IsRelay, IsTeamFormat);
        if (teams.Count == 0)
            return (new Dictionary<Guid, TeamPlacement>(), isTeamDay, isRelayDay);
        var legCourses = await LoadLegCourseCheckAsync(folder, day, settings, cancellationToken);
        return (TeamPlacements.Build(day, links, teams, settings, legCourses, IsRelay), isTeamDay, isRelayDay);
    }

    // The day's leg-number courses, read only when some relay group of the day takes its courses «за номером етапу».
    private async Task<LegCourseCheck?> LoadLegCourseCheckAsync(
        string folder, EventDay day, IReadOnlyList<GroupDaySettings> settings, CancellationToken cancellationToken)
    {
        var byBibGroups = LegCourseCheck.ByBibGroups(day, settings, IsRelay);
        if (byBibGroups.Count == 0)
            return null;
        var assignments = await _eventStore.GetLegCourseAssignmentsAsync(folder, day.Id, cancellationToken);
        var variants = await _eventStore.GetCourseVariantsAsync(folder, day.Id, cancellationToken);
        var groups = await _eventStore.GetGroupsAsync(folder, cancellationToken);
        return LegCourseCheck.For(byBibGroups, assignments, variants, groups);
    }

    public async Task<IReadOnlyDictionary<Guid, TeamPlacement>> GetTeamPlacementsAsync(
        Guid dayId, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return new Dictionary<Guid, TeamPlacement>();
        var folder = FolderPath;
        var day = (await _eventStore.GetDaysAsync(folder, cancellationToken)).FirstOrDefault(d => d.Id == dayId);
        if (day is null)
            return new Dictionary<Guid, TeamPlacement>();
        var links = await _eventStore.GetParticipantDaysAsync(folder, dayId, cancellationToken);
        var (byLink, _, _) = await LoadRelayPlacementsAsync(folder, day, links, cancellationToken);
        var byParticipant = new Dictionary<Guid, TeamPlacement>(byLink.Count);
        foreach (var link in links)
            if (byLink.TryGetValue(link.Id, out var place))
                byParticipant[link.ParticipantId] = place;
        return byParticipant;
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<RelayNumberCourse>>> GetRelayNumberCoursesAsync(
        Guid dayId, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return new Dictionary<Guid, IReadOnlyList<RelayNumberCourse>>();
        var folder = FolderPath;
        var assignments = await _eventStore.GetLegCourseAssignmentsAsync(folder, dayId, cancellationToken);
        if (assignments.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<RelayNumberCourse>>();
        var result = new Dictionary<Guid, IReadOnlyList<RelayNumberCourse>>();
        foreach (var team in await _eventStore.GetTeamsAsync(folder, dayId, cancellationToken))
            if (NumberCourses(team, assignments) is { Count: > 0 } courses)
                result[team.Id] = courses;
        return result;
    }

    // The courses the team's leg numbers were given in its own group, in leg order. A row naming no group is left out: it
    // applies in whichever group the team runs, so a move loses nothing there.
    private static IReadOnlyList<RelayNumberCourse> NumberCourses(Team team, IEnumerable<LegCourseAssignment> assignments) =>
        team.Number is not { } number
            ? []
            : assignments
                .Where(a => a.TeamNumber == number && a.GroupId == team.GroupId && a.CourseKey.Trim().Length > 0)
                .OrderBy(a => a.Leg)
                .Select(a => new RelayNumberCourse(number, a.Leg, a.CourseKey.Trim()))
                .ToList();

    // Everything a team cell edit of one runner on one day reads, in one place. TeamGroups: the day's groups of a team
    // format (relay or rogaine); RelayGroups: those of them that run legs.
    private sealed record RelayEdit(
        string Folder, EventDay Day, Guid ParticipantId, IReadOnlyList<ParticipantDay> Links, IReadOnlyList<Team> Teams,
        ParticipantDay? Own, Team? Current, IReadOnlyList<GroupDaySettings> Settings,
        IReadOnlyDictionary<Guid, GroupDaySettings> TeamGroups, IReadOnlySet<Guid> RelayGroups)
    {
        // The team's legs: at least 1 in a relay group (also a group off the day — the former default), 0 for a team
        // without legs (a rogaine team).
        public int LegCount(Team team) =>
            TeamGroups.ContainsKey(team.GroupId) && !RelayGroups.Contains(team.GroupId)
                ? 0
                : Math.Max(1, Settings.FirstOrDefault(s => s.GroupId == team.GroupId)?.LegCount ?? 1);

        public int MemberCount(Team team) => Links.Count(l => l.TeamId == team.Id);

        // Where a new team of the runner goes: their own group when it is a team one, else the day's only team group.
        public Guid? NewTeamGroup => Own?.GroupId is { } g && TeamGroups.ContainsKey(g) ? g
            : TeamGroups.Count == 1 ? TeamGroups.Keys.First() : null;
    }

    private async Task<RelayEdit?> LoadRelayEditAsync(Guid dayId, Guid participantId, CancellationToken cancellationToken)
    {
        if (CurrentEvent is null)
            return null;
        var folder = FolderPath;
        await EnsureDayEditableAsync(dayId, cancellationToken);
        var day = (await _eventStore.GetDaysAsync(folder, cancellationToken)).FirstOrDefault(d => d.Id == dayId);
        if (day is null)
            return null;

        var links = await _eventStore.GetParticipantDaysAsync(folder, dayId, cancellationToken);
        var teams = await _eventStore.GetTeamsAsync(folder, dayId, cancellationToken);
        var settings = await _eventStore.GetGroupDaySettingsAsync(folder, dayId, cancellationToken);
        var own = links.FirstOrDefault(l => l.ParticipantId == participantId);
        var current = own?.TeamId is { } ownTeam ? teams.FirstOrDefault(t => t.Id == ownTeam) : null;
        var teamGroups = settings
            .Where(s => IsTeamFormat(s.DisciplineOverride ?? day.DefaultDiscipline))
            .GroupBy(s => s.GroupId)
            .ToDictionary(g => g.Key, g => g.First());
        var relayGroups = teamGroups.Values
            .Where(s => IsRelay(s.DisciplineOverride ?? day.DefaultDiscipline))
            .Select(s => s.GroupId)
            .ToHashSet();
        return new RelayEdit(folder, day, participantId, links, teams, own, current, settings, teamGroups, relayGroups);
    }

    // The runner's place as it now stands (after a write), with the team's filled legs.
    private async Task<TeamPlacement?> CurrentPlaceAsync(RelayEdit edit, CancellationToken cancellationToken)
    {
        var links = await _eventStore.GetParticipantDaysAsync(edit.Folder, edit.Day.Id, cancellationToken);
        if (links.FirstOrDefault(l => l.ParticipantId == edit.ParticipantId) is not { } own)
            return null;
        var (byLink, _, _) = await LoadRelayPlacementsAsync(edit.Folder, edit.Day, links, cancellationToken);
        return byLink.GetValueOrDefault(own.Id);
    }

    public async Task<TeamPlacementOutcome> PlaceTeamRunnerAsync(
        TeamPlacementRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await LoadRelayEditAsync(request.DayId, request.ParticipantId, cancellationToken) is not { } edit)
            return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);

        // Off the team (with or without a leg): the runner stays on the day in their group (Р-22).
        if (request.TeamId is null && request.TeamNumber is null)
            return await ReleaseRunnerAsync(edit, cancellationToken);

        // The team by id (a leg edit on the runner's own team — it may have no number), else by number; a number the day
        // has no team for creates the team, like the import (Р-25).
        var team = request.TeamId is { } teamId
            ? edit.Teams.FirstOrDefault(t => t.Id == teamId)
            : edit.Teams.FirstOrDefault(t => t.Number == request.TeamNumber);
        if (team is not null)
            return await PlaceOnTeamAsync(edit, team, request.Leg, request.ReplaceOccupant, created: false, cancellationToken);
        if (request.TeamId is not null || request.TeamNumber is not { } number || number <= 0)
            return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);
        return await PlaceOnNewTeamAsync(edit, number, string.Empty, groupId: null, request.Leg, cancellationToken);
    }

    public async Task<TeamPlacementOutcome> EditRunnerTeamAsync(
        TeamCellEdit change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (await LoadRelayEditAsync(change.DayId, change.ParticipantId, cancellationToken) is not { } edit)
            return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);
        return change.Field == TeamField.Name
            ? await EditTeamNameAsync(edit, change, cancellationToken)
            : await EditTeamNumberAsync(edit, change, cancellationToken);
    }

    // «Команда»: like a rogaine team — the runner joins the team of that name (in their group first), a new name makes a
    // new team, an empty cell takes them off the team. A name no team has, typed for a runner already on a named team
    // with teammates, could also mean renaming that team: asked.
    private async Task<TeamPlacementOutcome> EditTeamNameAsync(
        RelayEdit edit, TeamCellEdit change, CancellationToken cancellationToken)
    {
        var name = (change.Value ?? string.Empty).Trim();
        var current = edit.Current;
        if (name.Length == 0)
            return current is null
                ? new TeamPlacementOutcome(TeamPlacementStatus.Unchanged)
                : await ReleaseRunnerAsync(edit, cancellationToken);
        if (current is not null && TextKey.Same(current.Name.Trim(), name))
            return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);

        var named = edit.Teams.Where(t => TextKey.Same(t.Name.Trim(), name)).ToList();
        var group = current?.GroupId ?? edit.Own?.GroupId;
        var inGroup = named.Where(t => t.GroupId == group).ToList();
        var target = inGroup.Count == 1 ? inGroup[0] : named.Count == 1 ? named[0] : null;
        if (target is null && named.Count > 1)
            return new TeamPlacementOutcome(TeamPlacementStatus.AmbiguousTeam, TeamName: name) { MemberCount = named.Count };
        if (target is not null)
            return await PlaceOnTeamAsync(edit, target, leg: null, replace: false, created: false, cancellationToken);

        if (current is null)
            return await PlaceOnNewTeamAsync(edit, number: null, name, groupId: null, leg: null, cancellationToken);
        // An unnamed team gets the name, and a runner alone on their team renames it — nothing else can be meant.
        var members = edit.MemberCount(current);
        if (current.Name.Trim().Length == 0 || members <= 1 || change.Choice == TeamChoice.ChangeTeam)
            return await ChangeTeamAsync(edit, current, current.Number, name, cancellationToken);
        if (change.Choice == TeamChoice.Ask)
            return new TeamPlacementOutcome(TeamPlacementStatus.ConfirmTeamChange, current.Number, TeamName: current.Name)
            {
                NewValue = name, MemberCount = members, CanMoveRunner = true
            };
        return await PlaceOnNewTeamAsync(edit, number: null, name, current.GroupId, leg: null, cancellationToken);
    }

    // «Номер команди»: the number belongs to the team, so changing it on a runner's row is asked — renumber the team for
    // all its runners, or move this runner to the team with that number (a new one when the day has none). A number
    // another team has can only mean moving the runner (asked too). A runner on no team joins the team with the number.
    private async Task<TeamPlacementOutcome> EditTeamNumberAsync(
        RelayEdit edit, TeamCellEdit change, CancellationToken cancellationToken)
    {
        var text = (change.Value ?? string.Empty).Trim();
        int? number = null;
        if (text.Length > 0)
        {
            if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                    out var parsed) || parsed <= 0)
                return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);
            number = parsed;
        }

        var current = edit.Current;
        if (current is null)
        {
            if (number is not { } wanted)
                return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);
            var existing = edit.Teams.FirstOrDefault(t => t.Number == wanted);
            return existing is not null
                ? await PlaceOnTeamAsync(edit, existing, leg: null, replace: false, created: false, cancellationToken)
                : await PlaceOnNewTeamAsync(edit, wanted, string.Empty, groupId: null, leg: null, cancellationToken);
        }
        if (current.Number == number)
            return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);

        var other = number is { } n ? edit.Teams.FirstOrDefault(t => t.Id != current.Id && t.Number == n) : null;
        if (other is not null)
            return change.Choice == TeamChoice.MoveRunner
                ? await PlaceOnTeamAsync(edit, other, leg: null, replace: false, created: false, cancellationToken)
                : new TeamPlacementOutcome(TeamPlacementStatus.NumberTaken, number, TeamName: current.Name)
                {
                    OtherTeam = TeamNumbers.Label(other.Number, other.Name)
                };

        switch (change.Choice)
        {
            case TeamChoice.Ask:
                return new TeamPlacementOutcome(TeamPlacementStatus.ConfirmTeamChange, current.Number, TeamName: current.Name)
                {
                    NewValue = text, MemberCount = edit.MemberCount(current), CanMoveRunner = true
                };
            case TeamChoice.ChangeTeam:
                return await ChangeTeamAsync(edit, current, number, current.Name, cancellationToken);
            default:
                // Only this runner: to a new team with the number in their group; a cleared number takes them off the team.
                return number is { } newNumber
                    ? await PlaceOnNewTeamAsync(edit, newNumber, string.Empty, current.GroupId, leg: null, cancellationToken)
                    : await ReleaseRunnerAsync(edit, cancellationToken);
        }
    }

    public async Task<TeamPlacementOutcome> ChangeTeamRunnerGroupAsync(
        TeamGroupEdit change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (await LoadRelayEditAsync(change.DayId, change.ParticipantId, cancellationToken) is not
                { Own: { } own, Current: { } team } edit
            || team.GroupId == change.GroupId
            || edit.Settings.All(s => s.GroupId != change.GroupId))
            return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);

        if (change.Choice == TeamChoice.ChangeTeam)
        {
            // The whole team, into another group of its kind (relay → relay, rogaine → rogaine): its runners follow
            // it there (Р-22).
            if (!edit.TeamGroups.ContainsKey(change.GroupId)
                || edit.RelayGroups.Contains(change.GroupId) != edit.RelayGroups.Contains(team.GroupId))
                return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);
            team.GroupId = change.GroupId;
            await _eventStore.UpdateTeamAsync(edit.Folder, team, cancellationToken);
            return new TeamPlacementOutcome(TeamPlacementStatus.TeamChanged, team.Number, own.Leg ?? 0,
                LegCount: edit.LegCount(team), Place: await CurrentPlaceAsync(edit, cancellationToken), TeamName: team.Name)
            {
                MemberCount = edit.MemberCount(team)
            };
        }

        // Only this runner: off the team, then into the group — they stay on the day.
        await _eventStore.ReleaseTeamRunnerAsync(edit.Folder, own.Id, cancellationToken);
        await _eventStore.SetParticipantDayGroupAsync(edit.Folder, change.ParticipantId, change.DayId, change.GroupId,
            cancellationToken);
        return new TeamPlacementOutcome(TeamPlacementStatus.Released, team.Number, own.Leg ?? 0, TeamName: team.Name);
    }

    // Renames / renumbers the runner's team for all its runners (a taken number was ruled out by the caller, Р-20).
    private async Task<TeamPlacementOutcome> ChangeTeamAsync(
        RelayEdit edit, Team team, int? number, string name, CancellationToken cancellationToken)
    {
        team.Number = number;
        team.Name = name;
        await _eventStore.UpdateTeamAsync(edit.Folder, team, cancellationToken);
        return new TeamPlacementOutcome(TeamPlacementStatus.TeamChanged, number, edit.Own?.Leg ?? 0,
            LegCount: edit.LegCount(team), Place: await CurrentPlaceAsync(edit, cancellationToken), TeamName: name)
        {
            MemberCount = edit.MemberCount(team)
        };
    }

    private async Task<TeamPlacementOutcome> ReleaseRunnerAsync(RelayEdit edit, CancellationToken cancellationToken)
    {
        if (edit.Own is null || edit.Current is null)
            return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged);
        await _eventStore.ReleaseTeamRunnerAsync(edit.Folder, edit.Own.Id, cancellationToken);
        return new TeamPlacementOutcome(TeamPlacementStatus.Released, edit.Current.Number, edit.Own.Leg ?? 0,
            TeamName: edit.Current.Name);
    }

    // A new team (number and/or name) in the given group — by default the runner's team group, else the day's only
    // one — with the runner on it.
    private async Task<TeamPlacementOutcome> PlaceOnNewTeamAsync(
        RelayEdit edit, int? number, string name, Guid? groupId, int? leg, CancellationToken cancellationToken)
    {
        if ((groupId ?? edit.NewTeamGroup) is not { } gid)
            return new TeamPlacementOutcome(edit.TeamGroups.Count == 0
                ? TeamPlacementStatus.NoRelayGroup : TeamPlacementStatus.AmbiguousGroup, number, TeamName: name);
        var team = new Team { EventDayId = edit.Day.Id, GroupId = gid, Number = number, Name = name };
        await _eventStore.AddTeamsAsync(edit.Folder, [team], cancellationToken);
        return await PlaceOnTeamAsync(edit, team, leg, replace: false, created: true, cancellationToken);
    }

    // Puts the runner on a leg of the team: the named leg, else the leg they have when it is free there, else the first
    // free one. A teammate's leg swaps the two; another runner's leg needs <paramref name="replace"/>. A team without
    // legs (rogaine) just takes the runner.
    private async Task<TeamPlacementOutcome> PlaceOnTeamAsync(
        RelayEdit edit, Team team, int? leg, bool replace, bool created, CancellationToken cancellationToken)
    {
        var own = edit.Own;
        var legCount = edit.LegCount(team);
        var sameTeam = own is not null && own.TeamId == team.Id;
        if (legCount == 0)
            return await JoinTeamAsync(edit, team, leg, created, cancellationToken);
        var mates = edit.Links.Where(l => l.TeamId == team.Id && l.ParticipantId != edit.ParticipantId).ToList();
        TeamPlacementOutcome Refused(TeamPlacementStatus status, int refusedLeg = 0) =>
            new(status, team.Number, refusedLeg, LegCount: legCount, TeamCreated: created, TeamName: team.Name);

        if (leg is null)
        {
            if (sameTeam && own!.Leg is not null)
                return Refused(TeamPlacementStatus.Unchanged, own.Leg.Value);
            // Keep the leg the runner had (moving between teams keeps «the 2nd leg»), else the first free one — also
            // for a runner the team has without a leg.
            bool Free(int l) => mates.All(m => m.Leg != l);
            leg = own?.Leg is { } kept && kept <= legCount && Free(kept)
                ? kept
                : Enumerable.Range(1, legCount).Cast<int?>().FirstOrDefault(l => Free(l!.Value));
            if (leg is null)
                return Refused(TeamPlacementStatus.TeamFull);
        }
        var target = leg.Value;
        if (target < 1 || target > legCount)
            return Refused(TeamPlacementStatus.LegOutOfRange, target);
        if (sameTeam && own!.Leg == target)
            return Refused(TeamPlacementStatus.Unchanged, target);

        var holder = mates.FirstOrDefault(m => m.Leg == target);
        var holderName = holder is null ? string.Empty : await ParticipantNameAsync(edit.Folder, holder.ParticipantId, cancellationToken);
        if (holder is not null && sameTeam && own!.Leg is { } previous)
        {
            // A teammate holds the leg: the two swap (reordering a team's legs is the usual edit here).
            await _eventStore.AssignRelayLegAsync(edit.Folder, team.Id, target, own.Id, cancellationToken);
            await _eventStore.AssignRelayLegAsync(edit.Folder, team.Id, previous, holder.Id, cancellationToken);
            return new TeamPlacementOutcome(TeamPlacementStatus.Swapped, team.Number, target, holderName, legCount,
                Place: await CurrentPlaceAsync(edit, cancellationToken), TeamName: team.Name);
        }
        if (holder is not null && !replace)
            return new TeamPlacementOutcome(TeamPlacementStatus.LegTaken, team.Number, target, holderName, legCount, created,
                TeamName: team.Name);

        // Puts the runner on the day in the team's group when they don't run it yet, else moves their group to the
        // team's (Р-22) — then onto the leg (the holder, if any, is left without one).
        var movedTo = string.Empty;
        if (own is not null && own.GroupId != team.GroupId)
            movedTo = (await _eventStore.GetGroupsAsync(edit.Folder, cancellationToken)).FirstOrDefault(g => g.Id == team.GroupId)?.Name
                ?? string.Empty;
        var linkId = await _eventStore.SetParticipantDayGroupAsync(
            edit.Folder, edit.ParticipantId, edit.Day.Id, team.GroupId, cancellationToken);
        await _eventStore.AssignRelayLegAsync(edit.Folder, team.Id, target, linkId, cancellationToken);
        return new TeamPlacementOutcome(TeamPlacementStatus.Placed, team.Number, target, holderName, legCount, created, movedTo,
            await CurrentPlaceAsync(edit, cancellationToken), team.Name);
    }

    // A runner onto a team without legs (rogaine): into the team's group (they join the day when not on it yet).
    private async Task<TeamPlacementOutcome> JoinTeamAsync(
        RelayEdit edit, Team team, int? leg, bool created, CancellationToken cancellationToken)
    {
        if (leg is { } asked)
            return new TeamPlacementOutcome(TeamPlacementStatus.LegOutOfRange, team.Number, asked, TeamCreated: created,
                TeamName: team.Name);
        if (edit.Own is { } own && own.TeamId == team.Id && own.GroupId == team.GroupId)
            return new TeamPlacementOutcome(TeamPlacementStatus.Unchanged, team.Number, TeamName: team.Name);

        var movedTo = string.Empty;
        if (edit.Own is not null && edit.Own.GroupId != team.GroupId)
            movedTo = (await _eventStore.GetGroupsAsync(edit.Folder, cancellationToken)).FirstOrDefault(g => g.Id == team.GroupId)?.Name
                ?? string.Empty;
        var linkId = await _eventStore.SetParticipantDayGroupAsync(
            edit.Folder, edit.ParticipantId, edit.Day.Id, team.GroupId, cancellationToken);
        await _eventStore.AssignTeamMemberAsync(edit.Folder, team.Id, linkId, cancellationToken);
        return new TeamPlacementOutcome(TeamPlacementStatus.Placed, team.Number, 0, TeamCreated: created, MovedToGroup: movedTo,
            Place: await CurrentPlaceAsync(edit, cancellationToken), TeamName: team.Name);
    }

    private async Task<string> ParticipantNameAsync(string folder, Guid participantId, CancellationToken cancellationToken) =>
        (await _eventStore.GetParticipantsAsync(folder, cancellationToken)).FirstOrDefault(p => p.Id == participantId)?.FullName.Trim()
        ?? string.Empty;

    private static RelayGroupSettings ToRelaySettings(
        GroupDaySettings s, string groupName, IReadOnlyList<string>? courseCodes) => new(
        s.Id, s.GroupId, groupName, Math.Max(1, s.LegCount ?? 1), s.MassStartTime,
        RelayRestartTimes.Parse(s.RestartTimesJson), s.RestartRanking,
        s.CourseAssignmentMode, s.TeamCourseSet, courseCodes ?? []);
}
