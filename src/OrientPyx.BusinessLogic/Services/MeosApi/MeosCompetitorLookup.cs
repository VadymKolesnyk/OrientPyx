using System.Text;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.BusinessLogic.Services.Mop;
using OrientPyx.Plugins.Sdk.Toolkit;

namespace OrientPyx.BusinessLogic.Services.MeosApi;

/// <summary>
/// MeOS's <c>lookup=competitor</c> (<c>restserver.cpp</c> lookup): <c>&lt;Competitors&gt;</c> of every runner found by
/// <c>card</c> (all with that chip), <c>name</c> [+ <c>club</c>] (only a single match), <c>id</c> (the MOP competitor id) and
/// <c>bib</c>, in that order — each with name, FSOU code, club, class, card, status, start, and after a finish the
/// finish, time, place and the gap to the best time of the class (a relay leg: of the leg), the team and leg, and the
/// splits: every course control with its time from the start and MeOS's analysis against the runners of the same class,
/// leg and course — «lost» on the leg and «behind» at the control (to the best), the place on the leg and at the
/// control. MeOS's «mistake» (its estimate of a mistake) is left blank. Times are shown as everywhere in OrientPyx
/// (<see cref="ShownTime"/>).
/// </summary>
internal static class MeosCompetitorLookup
{
    public static string Build(MeosApiDay day, Func<string, string?> value)
    {
        var found = new List<MeosApiRunner>();
        if (value("card") is { } card && MeosXml.Atoi(card) is var number && number > 0)
            found.AddRange(day.Runners.Where(r => r.Competitor.Card == number));
        if (value("name") is { } name)
        {
            var club = value("club");
            var named = day.Runners
                .Where(r => TextKey.Same(r.Base.Name, name)
                            && (string.IsNullOrEmpty(club) || TextKey.Same(day.Organisation(r.Base.Organisation), club)))
                .Take(2)
                .ToList();
            if (named.Count == 1) // MeOS answers a name only when it is unique
                found.Add(named[0]);
        }
        if (value("id") is { } id && day.Runner(MeosXml.Atoi(id)) is { } byId)
            found.Add(byId);
        if (value("bib") is { } bib && TextKey.Of(bib) is { Length: > 0 } and not "0"
            && day.Runners.FirstOrDefault(r => TextKey.Same(r.Base.Bib, bib)) is { } byBib)
            found.Add(byBib);

        var sb = new StringBuilder(MeosXml.Declaration);
        MeosXml.Open(sb, "Competitors", [("xmlns", MopXml.Namespace)]);
        foreach (var runner in found)
            Competitor(sb, day, runner);
        MeosXml.Close(sb, "Competitors");
        return sb.ToString();
    }

    private static void Competitor(StringBuilder sb, MeosApiDay day, MeosApiRunner runner)
    {
        var b = runner.Base;
        var data = runner.Data;
        MeosXml.Open(sb, "Competitor", [("id", MeosXml.Int(runner.Competitor.Id))]);
        MeosXml.Text(sb, "Name", b.Name);
        MeosXml.Text(sb, "ExternalId", data.ExternalId);
        MeosXml.Leaf(sb, "Club", [("id", MeosXml.Int(b.Organisation))], day.Organisation(b.Organisation));
        MeosXml.Leaf(sb, "Class", [("id", MeosXml.Int(b.Class))], day.ClassName(b.Class));
        MeosXml.Text(sb, "Card", MeosXml.Int(runner.Competitor.Card));
        var status = b.Preliminary ? MopStatus.Unknown : b.Status;
        MeosXml.Leaf(sb, "Status", [("code", MeosXml.Int((int)status))], StatusText(status));
        MeosXml.Text(sb, "Start", b.Start >= 0 ? MeosXml.Clock(TimeSpan.FromTicks(b.Start * TimeSpan.TicksPerSecond / 10)) : "-");
        if (data.Finish is { } finish)
        {
            MeosXml.Text(sb, "Finish", MeosXml.Clock(finish));
            MeosXml.Text(sb, "RunningTime", MeosXml.Span(data.RunningTime, data.TimeDecimals));
            MeosXml.Text(sb, "Place", b.Status == MopStatus.OK && data.Place is { } place && place > 0 ? MeosXml.Int(place) : string.Empty);
            MeosXml.Text(sb, "TimeAfter", TimeAfter(day, runner));
        }
        if (runner.Team is { } team)
        {
            MeosXml.Leaf(sb, "Team", [("id", MeosXml.Int(team.Id))], team.Base.Name);
            MeosXml.Text(sb, "Leg", MeosXml.Int(runner.Leg));
        }
        if ((data.Finish is not null || data.HasReadout) && data.Course.Count > 0)
            Splits(sb, day, runner);
        MeosXml.Close(sb, "Competitor");
    }

    // The gap to the best time of the class (of the leg in a relay) among the OK results, as the times are shown;
    // the en dash for the best one or none.
    private static string TimeAfter(MeosApiDay day, MeosApiRunner runner)
    {
        if (runner.Data.RunningTime is not { } own || own <= TimeSpan.Zero)
            return MeosXml.NoTime;
        var best = day.Runners
            .Where(r => r.Base.Class == runner.Base.Class && r.Leg == runner.Leg && r.Base.Status == MopStatus.OK && !r.Base.Preliminary)
            .Select(r => r.Data.RunningTime)
            .OfType<TimeSpan>()
            .Where(t => t > TimeSpan.Zero)
            .DefaultIfEmpty()
            .Min();
        return best > TimeSpan.Zero
            ? MeosXml.Span(ShownTime.Gap(own, best, runner.Data.TimeDecimals), runner.Data.TimeDecimals)
            : MeosXml.NoTime;
    }

    // Every course control: its name (the code), the time from the start and the analysis; a missed one has no time.
    private static void Splits(StringBuilder sb, MeosApiDay day, MeosApiRunner runner)
    {
        var course = runner.Data.Course;
        var key = CourseKey(course);
        var peers = day.Runners
            .Where(r => r.Base.Class == runner.Base.Class && r.Leg == runner.Leg && CourseKey(r.Data.Course) == key)
            .Select(r => Times(r.Data.Course))
            .ToList();
        var own = Times(course);

        MeosXml.Open(sb, "Splits", []);
        for (var i = 0; i < course.Count; i++)
        {
            MeosXml.Open(sb, "Control", [("number", MeosXml.Int(i + 1))]);
            MeosXml.Text(sb, "Name", course[i].Code);
            if (course[i].Elapsed is { } elapsed)
            {
                MeosXml.Text(sb, "Time", MeosXml.Span(elapsed));
                var legs = peers.Select(p => p.Leg[i]).OfType<TimeSpan>().ToList();
                var totals = peers.Select(p => p.Total[i]).OfType<TimeSpan>().ToList();
                MeosXml.Leaf(sb, "Analysis",
                [
                    ("lost", Behind(own.Leg[i], legs)),
                    ("behind", Behind(own.Total[i], totals)),
                    ("mistake", string.Empty),
                    ("leg", Place(own.Leg[i], legs)),
                    ("total", Place(own.Total[i], totals)),
                ], string.Empty);
            }
            MeosXml.Close(sb, "Control");
        }
        MeosXml.Close(sb, "Splits");
    }

    // Per course control: the time of the leg to it (from the previous control, or the start) and the time from the
    // start while no control before it was missed (MeOS's accumulated time); null where there is none.
    private static (TimeSpan?[] Leg, TimeSpan?[] Total) Times(IReadOnlyList<MopCourseSplit> course)
    {
        var leg = new TimeSpan?[course.Count];
        var total = new TimeSpan?[course.Count];
        var clean = true;
        for (var i = 0; i < course.Count; i++)
        {
            var at = course[i].Elapsed;
            if (at is not { } t)
            {
                clean = false;
                continue;
            }
            var before = i == 0 ? TimeSpan.Zero : course[i - 1].Elapsed;
            if (before is { } from && t - from > TimeSpan.Zero)
                leg[i] = t - from;
            if (clean)
                total[i] = t;
        }
        return (leg, total);
    }

    // The gap to the best of the times, as shown; blank when none or the best.
    private static string Behind(TimeSpan? own, IReadOnlyList<TimeSpan> all)
    {
        if (own is not { } t || all.Count == 0)
            return string.Empty;
        var gap = ShownTime.Gap(t, all.Min());
        return gap > TimeSpan.Zero ? MeosXml.Span(gap) : string.Empty;
    }

    // 1 + the times strictly better; blank without a time.
    private static string Place(TimeSpan? own, IReadOnlyList<TimeSpan> all) =>
        own is { } t ? MeosXml.Int(1 + all.Count(o => o < t)) : string.Empty;

    private static string CourseKey(IReadOnlyList<MopCourseSplit> course) =>
        string.Join(';', course.Select(c => $"{TextKey.Of(c.Code)}#{MeosXml.Int(c.Repeat)}"));

    // MeOS's status names (English MeOS, «for print»); the en dash for unknown.
    private static string StatusText(MopStatus status) => status switch
    {
        MopStatus.OK => "OK",
        MopStatus.MissingPunch => "MP",
        MopStatus.DidNotFinish => "DNF",
        MopStatus.Disqualified => "DISQ",
        MopStatus.OverTime => "OMT",
        MopStatus.OutOfCompetition => "OOC",
        MopStatus.DidNotStart => "DNS",
        _ => MeosXml.NoTime
    };
}
