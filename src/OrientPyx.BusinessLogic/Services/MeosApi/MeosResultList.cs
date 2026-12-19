using System.Text;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.BusinessLogic.Services.Mop;

namespace OrientPyx.BusinessLogic.Services.MeosApi;

/// <summary>What a <c>get=result</c> asks: the classes (none = all), whether preliminary results count, the most results
/// per class (ties kept), the relay leg (-1 = the last), the type named (null = the class's default) and whether runners
/// not finished yet are listed («allrunners»).</summary>
internal sealed record MeosResultQuery(
    IReadOnlySet<int> Classes, bool Preliminary, int Limit, int Leg, string? Type, bool AllRunners)
{
    /// <summary>The answer's cache key.</summary>
    public string Key => $"{string.Join(',', Classes.Order())}|{Preliminary}|{Limit}|{Leg}|{Type}|{AllRunners}";
}

/// <summary>
/// MeOS's <c>get=result</c> (<c>restserver.cpp</c> getData "result", <c>writePerson</c>): <c>&lt;MOPComplete&gt;</c> with one
/// <c>&lt;results type [leg] to="Finish"&gt;</c> of <c>&lt;person cls [team leg] stat [score] st [rt] [place]&gt;</c> (individual
/// classes) or <c>&lt;team cls stat [st] [rt] [place]&gt;</c> with the runner of the asked leg (relay classes), each with
/// <c>&lt;name id&gt;</c> and <c>&lt;org id&gt;</c>, sorted as MeOS sorts — class order, status, place, name — and cut per class
/// after <c>limit</c> results (a tie on the last place kept). The places are the protocol's (a relay runner's on the
/// leg), never re-ranked. Times are tenths (<c>st</c> since midnight), as the MOP document has them.
/// </summary>
internal static class MeosResultList
{
    /// <summary>MeOS's limit when none is asked.</summary>
    public const int NoLimit = 100000;

    private static readonly string[] Types = ["ClassIndividual", "LegIndividual", "ClassTeam"];

    // MeOS's types that rank across groups or courses — OrientPyx ranks within a group only.
    private static readonly string[] OtherRankings = ["GlobalIndividual", "CourseIndividual", "GlobalTeam"];

    /// <summary>
    /// Reads the parameters in MeOS's order and refuses as MeOS does («Invalid limit», «Unknown type», «Invalid leg») —
    /// and, in MeOS's words, what OrientPyx has no data for: results at or from a control (no radio controls), result
    /// modules, totals over earlier stages, rankings across groups or courses.
    /// </summary>
    public static MeosResultQuery Parse(Func<string, string?> value, IReadOnlySet<int> classes)
    {
        var preliminary = value("preliminary") is not { } prl || IsTrue(prl);
        if (value("module") is { Length: > 0 } module)
            throw MeosApiRefusal.NotSupported("module=" + module, "MeOS result modules");
        if (value("total") is { } total && IsTrue(total))
            throw MeosApiRefusal.NotSupported("total=" + total, "results over earlier stages");
        if (value("to") is { } to)
            throw MeosApiRefusal.NotSupported("to=" + to, "results at a control need radio controls");
        if (value("from") is { } from)
            throw MeosApiRefusal.NotSupported("from=" + from, "results from a control need radio controls");

        var limit = NoLimit;
        if (value("limit") is { } limitText)
        {
            limit = MeosXml.Atoi(limitText);
            if (limit <= 0)
                throw MeosApiRefusal.Meos("Invalid limit: " + limitText);
        }

        string? type = null;
        if (value("type") is { } typeText)
        {
            if (OtherRankings.Contains(typeText, StringComparer.Ordinal))
                throw MeosApiRefusal.NotSupported("type=" + typeText, "OrientPyx ranks within a group only");
            if (!Types.Contains(typeText, StringComparer.Ordinal))
                throw MeosApiRefusal.Meos("Unknown type: " + typeText);
            type = typeText;
        }

        var leg = -1;
        if (value("leg") is { } legText)
        {
            leg = MeosXml.Atoi(legText) - 1;
            if (leg is < 0 or > 32)
                throw MeosApiRefusal.Meos("Invalid leg: " + legText);
        }
        return new MeosResultQuery(classes, preliminary, limit, leg, type, value("allrunners") is not null);
    }

    public static string Build(MeosApiDay day, MeosResultQuery query)
    {
        // MeOS decides by the first asked class (the smallest id), else the first class: team results for a relay.
        var sample = query.Classes.Count > 0 && day.Classes.TryGetValue(query.Classes.Min(), out var asked)
            ? asked
            : day.Classes.Values.OrderBy(c => c.Order).ThenBy(c => c.Id).FirstOrDefault();
        var relay = sample is not null && day.RelayClasses.Contains(sample.Id);
        var teams = query.Type is null ? relay : query.Type == "ClassTeam";

        var attributes = new List<(string, string)> { ("type", query.Type?.ToLowerInvariant() ?? (teams ? "classteam" : "classindividual")) };
        if (relay)
            attributes.Add(("leg", query.Leg < 0 ? "Last" : MeosXml.Int(query.Leg + 1)));
        attributes.Add(("to", "Finish"));

        var sb = new StringBuilder(MeosXml.Declaration);
        MeosXml.Open(sb, "MOPComplete", [("xmlns", MopXml.Namespace)]);
        MeosXml.Open(sb, "results", attributes);
        if (teams)
            Teams(sb, day, query);
        else
            Individuals(sb, day, query, legwise: query.Type == "LegIndividual");
        MeosXml.Close(sb, "results");
        MeosXml.Close(sb, "MOPComplete");
        return sb.ToString();
    }

    // Every runner of the classes with a status or a time (all of them with «allrunners»); LegIndividual sorts a relay
    // class by leg first.
    private static void Individuals(StringBuilder sb, MeosApiDay day, MeosResultQuery query, bool legwise)
    {
        var results = day.Runners
            .Where(r => query.Classes.Count == 0 || query.Classes.Contains(r.Base.Class))
            .Where(r => r.Base.Status != MopStatus.Unknown || query.AllRunners)
            .Select(r => (Runner: r, Place: r.Base.Status == MopStatus.OK ? r.Data.Place ?? 0 : 0))
            .OrderBy(x => day.ClassOrder(x.Runner.Base.Class))
            .ThenBy(x => x.Runner.Base.Class)
            .ThenBy(x => legwise ? x.Runner.Leg : 0)
            .ThenBy(x => StatusOrder(x.Runner.Base.Status))
            .ThenBy(x => PlaceOrder(x.Place))
            .ThenBy(x => legwise ? x.Runner.Base.RunningTime : 0)
            .ThenBy(x => x.Runner.Base.Name, StringComparer.CurrentCulture);

        var limiter = new Limiter(query.Limit);
        foreach (var (runner, place) in results)
        {
            var status = runner.Base.Status;
            if (!limiter.Take(runner.Base.Class, place, status))
                continue;
            if (!query.Preliminary && runner.Base.Preliminary)
                status = MopStatus.Unknown;
            Person(sb, day, runner, status, place, withTeam: true);
        }
    }

    // The relay teams of the classes that have a status or a time, each with its runner on the asked leg (the last by
    // default) — the team's own result, as MeOS gives it at the finish whatever the leg.
    private static void Teams(StringBuilder sb, MeosApiDay day, MeosResultQuery query)
    {
        var results = day.Teams
            .Where(t => query.Classes.Count == 0 || query.Classes.Contains(t.Base.Class))
            .Where(t => t.Base.Status != MopStatus.Unknown)
            .Select(t => (Team: t, Status: t.Base.Preliminary ? MopStatus.Unknown : t.Base.Status,
                Place: t.Base.Status == MopStatus.OK ? t.Data.Place ?? 0 : 0))
            .OrderBy(x => day.ClassOrder(x.Team.Base.Class))
            .ThenBy(x => x.Team.Base.Class)
            .ThenBy(x => StatusOrder(x.Status))
            .ThenBy(x => PlaceOrder(x.Place))
            .ThenBy(x => x.Team.Base.Name, StringComparer.CurrentCulture);

        var limiter = new Limiter(query.Limit);
        foreach (var (team, status, place) in results)
        {
            var legs = team.Team.Legs;
            if (query.Leg >= legs.Count)
                continue;
            if (!limiter.Take(team.Base.Class, place, status))
                continue;

            var b = team.Base;
            var attributes = new List<(string, string)> { ("cls", MeosXml.Int(b.Class)), ("stat", MeosXml.Int((int)status)) };
            if (b.Start > day.ZeroTime)
                attributes.Add(("st", MeosXml.Int(b.Start)));
            if (b.RunningTime > 0)
                attributes.Add(("rt", MeosXml.Int(b.RunningTime)));
            if (place > 0)
                attributes.Add(("place", MeosXml.Int(place)));
            MeosXml.Open(sb, "team", attributes);
            MeosXml.Leaf(sb, "name", [("id", MeosXml.Int(team.Team.Id))], b.Name);
            if (b.Organisation > 0)
                MeosXml.Leaf(sb, "org", [("id", MeosXml.Int(b.Organisation))], day.Organisation(b.Organisation));
            var runnerId = legs[query.Leg < 0 ? legs.Count - 1 : query.Leg];
            if (runnerId > 0 && day.Runner(runnerId) is { } runner && runner.Base.Status != MopStatus.Unknown)
                Person(sb, day, runner, runner.Base.Status, place: 0, withTeam: false);
            MeosXml.Close(sb, "team");
        }
    }

    // MeOS's writePerson. «st» is written even without a start (the zero time then, as MeOS does).
    private static void Person(StringBuilder sb, MeosApiDay day, MeosApiRunner runner, MopStatus status, int place, bool withTeam)
    {
        var b = runner.Base;
        var attributes = new List<(string, string)> { ("cls", MeosXml.Int(b.Class)) };
        if (runner.Team is { } team)
        {
            if (withTeam)
                attributes.Add(("team", MeosXml.Int(team.Id)));
            attributes.Add(("leg", MeosXml.Int(runner.Leg)));
        }
        attributes.Add(("stat", MeosXml.Int((int)status)));
        if (runner.Data.Score is { } score && score > 0)
            attributes.Add(("score", MeosXml.Int(score)));
        attributes.Add(("st", MeosXml.Int(b.Start >= 0 ? b.Start : day.ZeroTime)));
        if (b.RunningTime > 0)
            attributes.Add(("rt", MeosXml.Int(b.RunningTime)));
        if (place > 0)
            attributes.Add(("place", MeosXml.Int(place)));
        MeosXml.Open(sb, "person", attributes);
        MeosXml.Leaf(sb, "name", [("id", MeosXml.Int(runner.Competitor.Id))], b.Name);
        if (b.Organisation > 0)
            MeosXml.Leaf(sb, "org", [("id", MeosXml.Int(b.Organisation))], day.Organisation(b.Organisation));
        MeosXml.Close(sb, "person");
    }

    private static bool IsTrue(string text) =>
        MeosXml.Atoi(text) > 0 || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);

    // MeOS's RunnerStatusOrderMap: OK, out of competition, over time, MP, DNF, DSQ, DNS, unknown.
    private static int StatusOrder(MopStatus status) => status switch
    {
        MopStatus.OK => 0,
        MopStatus.OutOfCompetition => 2,
        MopStatus.OverTime => 3,
        MopStatus.MissingPunch => 4,
        MopStatus.DidNotFinish => 5,
        MopStatus.Disqualified => 6,
        MopStatus.DidNotStart => 8,
        MopStatus.Unknown => 9,
        _ => 0
    };

    // An OK result without a place (one a discipline rule did not rank) goes after the placed ones.
    private static int PlaceOrder(int place) => place > 0 ? place : int.MaxValue;

    // MeOS's cut: past «limit» results of a class only an OK result sharing the last written place still goes in.
    private sealed class Limiter(int limit)
    {
        private int _class = -1;
        private int _count;
        private int _place = -1;

        public bool Take(int cls, int place, MopStatus status)
        {
            if (cls != _class)
            {
                _class = cls;
                _count = 0;
                _place = 1;
            }
            if (++_count > limit && (_place != place || status != MopStatus.OK))
                return false;
            _place = place;
            return true;
        }
    }
}
