using System.Globalization;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.BusinessLogic.Services.Mop;

namespace OrientPyx.BusinessLogic.Services.MeosApi;

/// <summary>A runner as the API sees one: the MOP competitor, the data it was built from and, in a relay, the team and
/// the leg (0 = none).</summary>
internal sealed record MeosApiRunner(MopCompetitor Competitor, MopRunnerData Data, MopTeam? Team, int Leg)
{
    public MopBase Base => Competitor.Base;
}

/// <summary>A relay team as the API sees one: the MOP team and the data it was built from.</summary>
internal sealed record MeosApiTeam(MopTeam Team, MopTeamData Data)
{
    public MopBase Base => Team.Base;
}

/// <summary>
/// One day as the MeOS-style API answers it: the MOP document (ids, MeOS statuses, times in tenths) joined with the data
/// it was built from (places, «Бали», the course as run). Built once per document and cached with it.
/// </summary>
internal sealed class MeosApiDay
{
    private readonly Dictionary<int, MeosApiRunner> _runners = [];

    public MeosApiDay(MopExportData data, MopDocument document)
    {
        Document = document;
        var ids = MopBuilder.Ids(data);
        Classes = document.Classes.ToDictionary(c => c.Id);
        Organisations = document.Organisations.ToDictionary(o => o.Id, o => o.Name);
        RelayClasses = data.Classes
            .Where(c => c.Relay && ids.Classes.ContainsKey(c.GroupId))
            .Select(c => ids.Classes[c.GroupId])
            .ToHashSet();

        var teams = document.Teams.ToDictionary(t => t.Id);
        Teams = data.Teams
            .Select(t => ids.Teams.TryGetValue(t.TeamId, out var id) && teams.TryGetValue(id, out var team)
                ? new MeosApiTeam(team, t)
                : null)
            .OfType<MeosApiTeam>()
            .OrderBy(t => t.Team.Id)
            .ToList();
        var legOf = new Dictionary<int, (MopTeam Team, int Leg)>();
        foreach (var team in document.Teams)
            for (var i = 0; i < team.Legs.Count; i++)
                if (team.Legs[i] > 0)
                    legOf.TryAdd(team.Legs[i], (team, i + 1));

        var competitors = document.Competitors.ToDictionary(c => c.Id);
        foreach (var r in data.Runners)
        {
            if (!ids.Competitors.TryGetValue(r.ParticipantId, out var id) || !competitors.TryGetValue(id, out var competitor)
                || _runners.ContainsKey(id))
                continue;
            MopTeam? team = null;
            var leg = 0;
            if (legOf.TryGetValue(id, out var on))
                (team, leg) = on;
            _runners[id] = new MeosApiRunner(competitor, r, team, leg);
        }
        Runners = _runners.Values.OrderBy(r => r.Competitor.Id).ToList();

        ZeroTime = TimeSpan.TryParseExact(document.Competition.ZeroTime, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var zero)
            ? MopBuilder.Tenths(zero)
            : 0;
    }

    public MopDocument Document { get; }

    public IReadOnlyDictionary<int, MopClass> Classes { get; }

    public IReadOnlyDictionary<int, string> Organisations { get; }

    /// <summary>The ids of the relay classes.</summary>
    public IReadOnlySet<int> RelayClasses { get; }

    /// <summary>The runners in competitor id order.</summary>
    public IReadOnlyList<MeosApiRunner> Runners { get; }

    /// <summary>The relay teams in team id order.</summary>
    public IReadOnlyList<MeosApiTeam> Teams { get; }

    /// <summary>The competition's zero time, in tenths since midnight.</summary>
    public int ZeroTime { get; }

    public MeosApiRunner? Runner(int id) => _runners.GetValueOrDefault(id);

    public string Organisation(int id) => Organisations.GetValueOrDefault(id) ?? string.Empty;

    public string ClassName(int id) => Classes.TryGetValue(id, out var c) ? c.Name : string.Empty;

    /// <summary>A class's position in the results: its order on the day (MeOS's sort index).</summary>
    public int ClassOrder(int id) => Classes.TryGetValue(id, out var c) ? c.Order : 0;
}
