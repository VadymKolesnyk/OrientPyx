using System.Globalization;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;

namespace OrientPyx.BusinessLogic.Services.Mop;

/// <summary>
/// Turns a day's <see cref="MopExportData"/> into a <see cref="MopDocument"/> the way MeOS's info server
/// (<c>InfoCompetition::synchronize</c>) fills one: MOP ids from <see cref="MopIds"/> over the whole sets, times in tenths
/// (cut, never rounded up), the MeOS status rules (a time with no status = OK «preliminary»; «поза конкурсом» without a
/// time = unknown), the input total combined with the runner's own status. Controls are all «offline»: the splits ride
/// on the read-out (<see cref="MopOptions.SplitsAfterReadout"/>). Only the organisations runners use are written.
/// Rogaine and score formats go out as time and status — MOP has no points.
/// </summary>
public static class MopBuilder
{
    private const long TicksPerTenth = TimeSpan.TicksPerSecond / 10;

    public static MopDocument Build(MopExportData data, MopOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);

        var (groupIds, runnerIds, teamIds, orgIds) = Ids(data);
        var controlIds = MopIds.AssignControls(data.ControlCodes
            .Concat(data.Classes.SelectMany(c => c.LegControls.SelectMany(l => l)))
            .Concat(data.Runners.SelectMany(r => r.Splits.Select(s => s.Code))));

        // The control ids written: every class's legs and every runner's splits; the code that names each.
        var used = new SortedDictionary<int, string>();

        var classes = new List<MopClass>(data.Classes.Count);
        var classOf = new Dictionary<Guid, int>();
        foreach (var c in data.Classes)
        {
            var id = groupIds[c.GroupId];
            if (!classOf.TryAdd(c.GroupId, id))
                continue;
            var radio = c.LegControls.Select(leg =>
            {
                var ids = MopIds.CourseControls(leg, controlIds);
                for (var i = 0; i < leg.Count; i++)
                    used.TryAdd(ids[i], leg[i].Trim());
                return ids;
            }).ToList();
            var length = c.DistanceKm is { } km and > 0 ? (int)Math.Round(km * 1000m, MidpointRounding.AwayFromZero) : 0;
            classes.Add(new MopClass(id, c.Order, radio, length, c.Name.Trim()));
        }

        var orgsUsed = new SortedDictionary<int, string>();
        int Organisation(Guid? club, Guid? region)
        {
            var (first, second) = options.Organisation == IofOrganisationSource.Region ? (region, club) : (club, region);
            foreach (var id in new[] { first, second })
            {
                if (id is not { } key)
                    continue;
                var name = data.Clubs.GetValueOrDefault(key) ?? data.Regions.GetValueOrDefault(key);
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var orgId = orgIds[key];
                orgsUsed.TryAdd(orgId, name.Trim());
                return orgId;
            }
            return 0;
        }

        var competitors = new List<MopCompetitor>(data.Runners.Count);
        var sent = new HashSet<Guid>();
        foreach (var r in data.Runners)
        {
            if (!classOf.TryGetValue(r.GroupId, out var cls) || !sent.Add(r.ParticipantId))
                continue; // «без групи» and a group not on the day are not sent

            var radio = new List<MopRadioTime>();
            if (options.SplitsAfterReadout && r.HasReadout)
            {
                foreach (var split in r.Splits)
                {
                    var time = Tenths(split.Elapsed);
                    if (time <= 0)
                        continue;
                    var code = split.Code.Trim();
                    if (!controlIds.TryGetValue(code, out var id))
                        continue;
                    var control = id + MopIds.RepeatStep * split.Repeat;
                    used.TryAdd(control, code);
                    radio.Add(new MopRadioTime(control, time));
                }
            }

            var status = StatusOf(r.Status, r.OutOfCompetition, r.HasReadout, data.Event.DayLocked);
            var b = Base(Organisation(r.ClubId, r.RegionId), cls, status, r.Start, r.RunningTime, r.Bib, r.Name);
            var inputStatus = r.Input?.Status ?? MopStatus.OK;
            // MeOS: an input OK with an unknown own status stays unknown; otherwise the worse of the two.
            var total = b.Status == MopStatus.Unknown && inputStatus == MopStatus.OK
                ? MopStatus.Unknown
                : (MopStatus)Math.Max((int)inputStatus, (int)b.Status);
            competitors.Add(new MopCompetitor(
                runnerIds[r.ParticipantId], Card(r.Chip), b, radio, r.Input is { } input ? Tenths(input.Time) : 0, total));
        }

        var teams = new List<MopTeam>(data.Teams.Count);
        foreach (var t in data.Teams)
        {
            if (!classOf.TryGetValue(t.GroupId, out var cls))
                continue;
            var status = t.Status == FinishStatus.None
                ? data.Event.DayLocked
                    ? t.AnyLegRead ? MopStatus.DidNotFinish : MopStatus.DidNotStart
                    : MopStatus.Unknown
                : StatusOf(t.Status, t.OutOfCompetition, hasReadout: true, data.Event.DayLocked);
            var legs = t.Legs.Select(p => p is { } id && sent.Contains(id) ? runnerIds[id] : 0).ToList();
            var b = Base(Organisation(t.ClubId, t.RegionId), cls, status, t.Start, t.Time, t.Bib, t.Name);
            teams.Add(new MopTeam(teamIds[t.TeamId], b, legs));
        }

        return new MopDocument(
            Competition(data, options, competitors, teams),
            Controls(used),
            classes.OrderBy(c => c.Id).ToList(),
            orgsUsed.Select(o => new MopOrganisation(o.Key, o.Value)).ToList(),
            teams.OrderBy(t => t.Id).ToList(),
            competitors.OrderBy(c => c.Id).ToList());
    }

    /// <summary>The MOP ids of a day's groups, participants, relay teams and clubs + regions, each assigned over the whole
    /// set (<see cref="MopIds.Assign"/>) — the ids <see cref="Build"/> writes.</summary>
    public static MopIdMap Ids(MopExportData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new MopIdMap(
            MopIds.Assign(data.GroupIds.Concat(data.Classes.Select(c => c.GroupId))),
            MopIds.Assign(data.ParticipantIds.Concat(data.Runners.Select(r => r.ParticipantId))),
            MopIds.Assign(data.Teams.Select(t => t.TeamId)),
            MopIds.Assign(data.Clubs.Keys.Concat(data.Regions.Keys)));
    }

    /// <summary>
    /// The MOP status of a result: OK (or <see cref="MopStatus.OutOfCompetition"/> «поза конкурсом»), MP, DNF, DSQ, OVT,
    /// DNS; no status = DNS once the day is closed and nothing was read, else unknown (not started / running).
    /// </summary>
    public static MopStatus StatusOf(FinishStatus status, bool outOfCompetition, bool hasReadout, bool dayLocked) =>
        status switch
        {
            FinishStatus.Ok => outOfCompetition ? MopStatus.OutOfCompetition : MopStatus.OK,
            FinishStatus.Mp => MopStatus.MissingPunch,
            FinishStatus.Dnf => MopStatus.DidNotFinish,
            FinishStatus.Dsq => MopStatus.Disqualified,
            FinishStatus.Ovt => MopStatus.OverTime,
            FinishStatus.Dns => MopStatus.DidNotStart,
            _ => !hasReadout && dayLocked ? MopStatus.DidNotStart : MopStatus.Unknown
        };

    /// <summary>The worse of two statuses — the larger MOP code, as MeOS totals them.</summary>
    public static MopStatus Worse(MopStatus a, MopStatus b) => (MopStatus)Math.Max((int)a, (int)b);

    /// <summary>A duration in whole tenths of a second (cut).</summary>
    public static int Tenths(TimeSpan span) => (int)(span.Ticks / TicksPerTenth);

    // <base>, with MeOS's rules: a time with an unknown status is OK «preliminary»; «поза конкурсом» without a time is
    // unknown; no start = -1.
    private static MopBase Base(int org, int cls, MopStatus status, TimeSpan? start, TimeSpan? time, string bib, string name)
    {
        var rt = time is { } t && t > TimeSpan.Zero ? Tenths(t) : 0;
        var preliminary = false;
        if (rt > 0 && status == MopStatus.Unknown)
        {
            status = MopStatus.OK;
            preliminary = true;
        }
        else if (rt <= 0 && status == MopStatus.OutOfCompetition)
            status = MopStatus.Unknown;
        var st = start is { } s ? Tenths(TimeOfDay(s)) : -1;
        return new MopBase(org, cls, status, preliminary, st, rt, bib.Trim(), name.Trim());
    }

    // <competition>: the name (+ « — День N» for one day of several), the day's date, the organiser and the zero time —
    // the earliest start of the day, cut down to the hour (00:00:00 without starts).
    private static MopCompetition Competition(
        MopExportData data, MopOptions options, IReadOnlyList<MopCompetitor> competitors, IReadOnlyList<MopTeam> teams)
    {
        var e = data.Event;
        var name = e.Name.Trim();
        if (e.DayCount > 1 && options.DayLabel.Trim().Length > 0)
            name = $"{name} — {options.DayLabel.Trim()} {e.DayNumber.ToString(CultureInfo.InvariantCulture)}";
        var first = competitors.Select(c => c.Base.Start).Concat(teams.Select(t => t.Base.Start))
            .Where(s => s >= 0).DefaultIfEmpty(0).Min();
        var zero = TimeSpan.FromHours(first / 36000);
        return new MopCompetition(
            name,
            e.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            e.Organiser.Trim(),
            string.Empty,
            zero.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture));
    }

    // <ctrl>: the code; a control visited more than once in a course is «31-1», «31-2» (MeOS names each visit).
    private static List<MopControl> Controls(SortedDictionary<int, string> used)
    {
        var visits = used.Keys.GroupBy(id => id % MopIds.RepeatStep).ToDictionary(g => g.Key, g => g.Count());
        return used.Select(kv => new MopControl(kv.Key, visits[kv.Key % MopIds.RepeatStep] > 1
            ? $"{kv.Value}-{(kv.Key / MopIds.RepeatStep + 1).ToString(CultureInfo.InvariantCulture)}"
            : kv.Value)).ToList();
    }

    // The chip as MeOS's card number; a non-numeric or blank chip is 0.
    private static int Card(string chip) =>
        int.TryParse(chip.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static TimeSpan TimeOfDay(TimeSpan clock)
    {
        var ticks = clock.Ticks % TimeSpan.TicksPerDay;
        return TimeSpan.FromTicks(ticks < 0 ? ticks + TimeSpan.TicksPerDay : ticks);
    }
}

/// <summary>The MOP ids of a day's data by Guid (<see cref="MopBuilder.Ids"/>).</summary>
public sealed record MopIdMap(
    IReadOnlyDictionary<Guid, int> Classes,
    IReadOnlyDictionary<Guid, int> Competitors,
    IReadOnlyDictionary<Guid, int> Teams,
    IReadOnlyDictionary<Guid, int> Organisations);
