using System.Text.Json;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Results;

namespace OrientPyx.BusinessLogic.Services;

// The overall team standings (загальнокомандний залік): the settings and the data the builder adds up.
public sealed partial class CompetitionEditorService
{
    public async Task<TeamStandingsSettings> GetTeamStandingsSettingsAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return new TeamStandingsSettings();

        var folder = FolderPath;
        var settings = await ReadTeamStandingsAsync(folder, cancellationToken);
        var days = await _eventStore.GetDaysAsync(folder, cancellationToken);
        settings.Reconcile(days.Select(d => new EventDayRef(d.Id, d.Number)).ToList());
        return settings;
    }

    // The stored standings as saved (an unreadable row reads as none).
    private async Task<TeamStandingsSettings> ReadTeamStandingsAsync(string folder, CancellationToken cancellationToken)
    {
        var json = await _eventStore.GetTeamStandingsJsonAsync(folder, cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new TeamStandingsSettings();
        try
        {
            return JsonSerializer.Deserialize<TeamStandingsSettings>(json) ?? new TeamStandingsSettings();
        }
        catch (JsonException)
        {
            return new TeamStandingsSettings();
        }
    }

    public Task SaveTeamStandingsSettingsAsync(TeamStandingsSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (CurrentEvent is null)
            return Task.CompletedTask;
        return _eventStore.SaveTeamStandingsJsonAsync(FolderPath, JsonSerializer.Serialize(settings), cancellationToken);
    }

    public async Task<TeamStandingsData> GetTeamStandingsDataAsync(IReadOnlyCollection<Guid> dayIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dayIds);
        if (CurrentEvent is null)
            return TeamStandingsData.Empty;

        var folder = FolderPath;
        var days = (await _eventStore.GetDaysAsync(folder, cancellationToken)).OrderBy(d => d.Number).ToList();
        var groups = await _eventStore.GetGroupsAsync(folder, cancellationToken);
        var participants = await _eventStore.GetParticipantsAsync(folder, cancellationToken);
        var regions = (await _eventStore.GetRegionsAsync(folder, cancellationToken)).ToDictionary(r => r.Id, r => r.Name);
        var clubs = (await _eventStore.GetClubsAsync(folder, cancellationToken)).ToDictionary(c => c.Id, c => c.Name);
        var dusshes = (await _eventStore.GetDusshesAsync(folder, cancellationToken)).ToDictionary(d => d.Id, d => d.Name);
        var info = await _eventStore.GetCompetitionInfoAsync(folder, cancellationToken);
        var rules = await _resultsAppData.GetPointsRulesAsync(cancellationToken);

        var dayData = new List<TeamStandingsDayData>();
        foreach (var day in days.Where(d => dayIds.Contains(d.Id)))
        {
            // The protocols' own data of the day: the same places and «Очки» they print.
            var snapshot = await _eventStore.GetDaySnapshotAsync(folder, day.Id, cancellationToken);
            var (protocol, _) = await ReadResultProtocolDataAsync(folder, snapshot, day, cancellationToken);
            var ruleById = PointsRuleCopies.WithCopies(rules, snapshot.Info?.PointsRulesJson).ToDictionary(r => r.Id);
            var settingsByGroup = snapshot.GroupDaySettings.ToDictionary(s => s.GroupId);
            var sections = protocol.Groups
                .Select(g => StandingsSectionOf(g, settingsByGroup.GetValueOrDefault(g.GroupId), snapshot.Info, ruleById))
                .ToList();
            dayData.Add(new TeamStandingsDayData(day.Id, day.Number, day.Date, sections));
        }

        string NameOf(Guid? id, Dictionary<Guid, string> names) =>
            id is { } key && names.TryGetValue(key, out var name) ? name.Trim() : string.Empty;
        var people = participants.ToDictionary(p => p.Id, p => new TeamStandingsPerson(
            p.Id, p.FullName.Trim(), p.BirthDate?.Year,
            p.RegionId, NameOf(p.RegionId, regions), p.ClubId, NameOf(p.ClubId, clubs), p.DusshId, NameOf(p.DusshId, dusshes),
            p.ScoringTeamNumber, p.Sex));

        return new TeamStandingsData(
            dayData,
            groups.OrderBy(g => g.Name, Text.NaturalText.Comparer).Select((g, i) => new TeamStandingsGroupInfo(g.Id, g.Name, i)).ToList(),
            people,
            OfficialsFrom(info));
    }

    // Pure; the standings page and the assistant get theirs from DI, the online publication uses this one.
    private static readonly TeamStandingsBuilder OnlineStandingsBuilder = new();

    public async Task<OnlineTeamStandings> GetOnlineTeamStandingsAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return OnlineTeamStandings.Empty;

        var published = (await GetTeamStandingsSettingsAsync(cancellationToken)).Standings
            .Where(s => s.PublishOnline && s.Name.Trim().Length > 0)
            .ToList();
        if (published.Count == 0)
            return OnlineTeamStandings.Empty;

        var dayIds = published.SelectMany(s => s.Days.Where(d => d.Counted).Select(d => d.DayId)).Distinct().ToList();
        var data = await GetTeamStandingsDataAsync(dayIds, cancellationToken);
        return new OnlineTeamStandings(published
            .Select(s =>
            {
                var result = OnlineStandingsBuilder.Build(s, data);
                return new OnlineTeamStanding(s.Id, s.Name.Trim(), result.Days.Select(d => d.Number).ToList(),
                    result.Teams
                        .Select(t => new OnlineTeamStandingRow(t.Key.Id, t.Name, t.Place, t.Total, t.DayTotals, t.OutOfCompetition))
                        .ToList());
            })
            .ToList());
    }

    // One protocol section as the standings read it: individual rows, relay teams, or the rows of a rogaine grouped by
    // team (every member carries the team's place and «Очки» — the team counts once).
    private TeamStandingsSection StandingsSectionOf(
        ResultProtocolGroup group, GroupDaySettings? settings, CompetitionInfo? info, IReadOnlyDictionary<Guid, PointsRule> rules)
    {
        var strategy = _strategies.For(group.Discipline);
        var hasRule = !strategy.IsUnknown
            && ((group.Competitors != CompetitorModel.TeamWithLegs && strategy.AwardsOwnPoints)
                || GroupPointsRule.RuleOf(settings, info, rules) is not null);

        IReadOnlyList<TeamStandingsEntry> individuals = [];
        IReadOnlyList<TeamStandingsTeamEntry> teams = [];
        switch (group.Competitors)
        {
            case CompetitorModel.TeamWithLegs:
                teams = (group.RelayTeams ?? [])
                    .Select(t => new TeamStandingsTeamEntry(t.Name, t.Number, t.Result?.Place, t.Result?.Points,
                        t.Result?.Status ?? FinishStatus.None, t.Result?.OutOfCompetition ?? false,
                        t.Legs.Where(l => l.Runner is not null).Select(l => l.Runner!.ParticipantId).Distinct().ToList()))
                    .ToList();
                break;
            case CompetitorModel.Team:
                teams = group.Rows
                    .Where(r => r.Team.Trim().Length > 0)
                    .GroupBy(r => TextKey.Of(r.Team))
                    .Select(g =>
                    {
                        var lead = g.FirstOrDefault(r => r.Result.Place is not null) ?? g.First();
                        return new TeamStandingsTeamEntry(lead.Team.Trim(), null, lead.Result.Place, lead.Result.Points,
                            lead.Result.Status, lead.Result.OutOfCompetition, g.Select(r => r.ParticipantId).Distinct().ToList());
                    })
                    .ToList();
                break;
            default:
                individuals = group.Rows
                    .Select(r => new TeamStandingsEntry(r.ParticipantId, r.Result.Place, r.Result.Status, r.Result.Points,
                        r.Result.OutOfCompetition))
                    .ToList();
                break;
        }
        return new TeamStandingsSection(group.GroupId, group.Name, group.Competitors, hasRule, individuals, teams);
    }
}
