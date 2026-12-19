using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using LiveResults.Client.Parsers;
using LiveResults.Model;

namespace LrCheck;

// Reads IOF XML files with LiveResults Client's own parser (the folder-watching «IOF XML» source) and compares every
// runner it makes with what the file says: name, club, class (relay: «class-leg»), status, time, start and splits.
//   dotnet run --project scripts/consumers/lr-check -property:LiveResultsDir=<checkout> -- <file.xml> [...]
//   dotnet run --project scripts/consumers/lr-check -property:LiveResultsDir=<checkout> -- --watch <empty folder>
// The files come from Core/IofConsumerTests (tests/TestResults/<run>/consumers). Exit code 1 when a runner reads
// differently; «note» lines are known limits. --watch shows what LiveResults' folder watch (Filter *.xml, NotifyFilter
// LastWrite, Changed) reports for a file written in place, or as a temp file moved over it with and without a touch.
internal static class Program
{
    private static readonly XNamespace Ns = "http://www.orienteering.org/datastandard/3.0";
    private static int _failures;

    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--watch")
            return WatchCheck.Run(args[1]);
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: LrCheck <file.xml> [...]");
            return 2;
        }
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("local time zone: " + TimeZoneInfo.Local.Id);
        foreach (var file in args)
        {
            Console.WriteLine(Path.GetFileName(file));
            var log = new List<string>();
            Runner[] runners;
            try
            {
                runners = IofXmlParser.ParseXmlData(File.ReadAllBytes(file), log.Add, false,
                    new IofXmlParser.IDCalculator(0).CalculateID, true, out _);
            }
            catch (Exception e)
            {
                Fail("parser threw: " + e.GetType().Name + ": " + e.Message);
                continue;
            }
            foreach (var line in log)
                Console.WriteLine("  log: " + line);
            var expected = Expected(XDocument.Load(file));
            Compare(runners, expected);
            Console.WriteLine("  " + runners.Length + " runners read (" + string.Join(", ",
                runners.GroupBy(r => r.Class).Select(g => g.Key + ": " + g.Count())) + ")");
        }
        Console.WriteLine(_failures == 0 ? "LiveResults: all files read as written" : "LiveResults: " + _failures + " problem(s)");
        return _failures == 0 ? 0 : 1;
    }

    private static void Fail(string message)
    {
        _failures++;
        Console.WriteLine("  FAIL " + message);
    }

    private static void Note(string message) => Console.WriteLine("  note " + message);

    private sealed record Want(string Name, string Club, string Class, int? Status, int? Time, int? Start, string Splits);

    // LiveResults' status codes: 0 OK, 1 DNS, 2 DNF, 3 MP, 4 DSQ, 5 OT, 9/10 not started / running. (Its parser files
    // DidNotFinish under 3 — kept, it is the consumer's own table.)
    private static int Code(string status) => status.ToLowerInvariant() switch
    {
        "ok" => 0,
        "didnotstart" => 1,
        "missingpunch" or "didnotfinish" => 3,
        "disqualified" => 4,
        "overtime" => 5,
        _ => 10
    };

    private static string Text(XElement e, params string[] path)
    {
        foreach (var name in path)
        {
            e = e?.Element(Ns + name);
            if (e is null)
                return null;
        }
        return e.Value;
    }

    private static string NameOf(XElement owner)
    {
        var given = Text(owner, "Person", "Name", "Given") ?? "";
        var family = Text(owner, "Person", "Name", "Family") ?? "";
        var name = (given + " " + family).Trim();
        return name.Length == 0 ? "n.n" : name;
    }

    // Hundredths since midnight of the clock the file states (the competition's own wall time).
    private static int? Clock(string iso) =>
        iso is null ? null : (int)(DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture).TimeOfDay.TotalMilliseconds / 10);

    private static int Hundredths(string seconds) => (int)(double.Parse(seconds, CultureInfo.InvariantCulture) * 100);

    private static string Splits(XElement result)
    {
        var seen = new List<int>();
        var parts = new List<string>();
        foreach (var split in result.Elements(Ns + "SplitTime"))
        {
            var code = Text(split, "ControlCode");
            var time = Text(split, "Time");
            if (time is null || !int.TryParse(code, out var c) || c == 999)
                continue;
            c += 1000;
            while (seen.Contains(c))
                c += 1000;
            seen.Add(c);
            parts.Add(c + "@" + Hundredths(time));
        }
        return string.Join(" ", parts);
    }

    private static List<Want> Expected(XDocument doc)
    {
        var list = new List<Want>();
        var root = doc.Root!.Name.LocalName;
        foreach (var cls in doc.Descendants(Ns + (root == "StartList" ? "ClassStart" : "ClassResult")))
        {
            var className = Text(cls, "Class", "Name");
            foreach (var team in cls.Elements(Ns + (root == "StartList" ? "TeamStart" : "TeamResult")))
            {
                var teamName = Text(team, "Name");
                // The team's standing after each leg: OK while every leg so far is OK, else the first failure.
                var members = team.Elements(Ns + (root == "StartList" ? "TeamMemberStart" : "TeamMemberResult"))
                    .Select(m => (Member: m, Race: m.Element(Ns + (root == "StartList" ? "Start" : "Result"))))
                    .Where(m => Text(m.Race, "Leg") is not null)
                    .OrderBy(m => int.Parse(Text(m.Race, "Leg")!, CultureInfo.InvariantCulture))
                    .ToList();
                // A patrol (every member on leg 1) is one result: the team's, in OverallResult.
                var patrol = members.Count > 1 && members.All(m => Text(m.Race, "Leg") == "1");
                string after = "OK";
                var total = 0;
                foreach (var (member, race) in members)
                {
                    var leg = Text(race, "Leg");
                    if (root == "StartList")
                    {
                        var start = Clock(Text(race, "StartTime"));
                        list.Add(new Want(NameOf(member), teamName, className + "-" + leg, start is null ? 9 : null, start is null ? -9 : null, start, ""));
                        continue;
                    }
                    var own = Text(race, "Status") ?? "Inactive";
                    if (patrol)
                    {
                        var teamStatus = Text(race, "OverallResult", "Status") ?? "Inactive";
                        if (teamStatus is "NotCompeting" or "Cancelled")
                            continue;
                        var teamTime = Text(race, "OverallResult", "Time");
                        list.Add(new Want(NameOf(member), teamName, className + "-" + leg, Code(teamStatus),
                            teamStatus is "DidNotFinish" or "DidNotStart" ? -3 : teamTime is null ? -10 : Hundredths(teamTime),
                            Clock(Text(race, "StartTime")), Splits(race)));
                        continue;
                    }
                    if (own is "NotCompeting" or "Cancelled")
                        continue;
                    if (after == "OK")
                        after = own;
                    total += Text(race, "Time") is { } t ? Hundredths(t) : 0;
                    var status = Code(after);
                    int? time = status == 0 ? total : null;
                    if (after is "DidNotFinish" or "DidNotStart")
                        time = -3;
                    list.Add(new Want(NameOf(member), teamName, className + "-" + leg, status, time, Clock(Text(race, "StartTime")), Splits(race)));
                }
            }
            foreach (var person in cls.Elements(Ns + (root == "StartList" ? "PersonStart" : "PersonResult")))
            {
                var club = Text(person, "Organisation", "Name") ?? "";
                if (root == "StartList")
                {
                    var start = Clock(Text(person, "Start", "StartTime"));
                    if (start is not null)
                        list.Add(new Want(NameOf(person), club, className, null, null, start, ""));
                    continue;
                }
                // LiveResults reads the first Result: its status and time, and the splits of every Result.
                var races = person.Elements(Ns + "Result").ToList();
                var result = races[0];
                if (races.Count > 1)
                    Note(NameOf(person) + ": " + races.Count + " races in one PersonResult — LiveResults shows the first and " +
                        "merges the splits of all: give it one day");
                var st = Text(result, "Status");
                if (st is null || st is "NotCompeting" or "Cancelled")
                    continue;
                var code = Code(st);
                int? t2 = Text(result, "Time") is { } tt ? Hundredths(tt) : -10;
                if (st is "DidNotFinish" or "DidNotStart")
                    t2 = -3;
                list.Add(new Want(NameOf(person), club, className, code, t2, Clock(Text(result, "StartTime")),
                    races.Count > 1 ? null : Splits(result)));
            }
        }
        return list;
    }

    private static void Compare(Runner[] runners, List<Want> expected)
    {
        if (runners.Length != expected.Count)
            Fail("runners " + runners.Length + " != " + expected.Count + " expected");
        var left = runners.ToList();
        foreach (var want in expected)
        {
            var got = left.FirstOrDefault(r => r.Name == want.Name && r.Class == want.Class);
            if (got is null)
            {
                Fail(want.Class + " / " + want.Name + ": not read");
                continue;
            }
            left.Remove(got);
            var where = want.Class + " / " + want.Name;
            if (got.Club != want.Club)
                Fail(where + ": club «" + got.Club + "», file «" + want.Club + "»");
            if (want.Status is { } s && got.Status != s)
                Fail(where + ": status " + got.Status + ", expected " + s);
            if (want.Time is { } t && got.Time != t)
                Fail(where + ": time " + got.Time + ", expected " + t);
            if (want.Start is { } st && got.StartTime != st)
                Fail(where + ": start " + got.StartTime + ", file " + st);
            var splits = string.Join(" ", (got.SplitTimes ?? []).Select(x => x.Control + "@" + x.Time));
            if (want.Splits is not null && splits != want.Splits)
                Fail(where + ": splits «" + splits + "», file «" + want.Splits + "»");
        }
        foreach (var extra in left)
            Fail(extra.Class + " / " + extra.Name + ": read but not expected");
    }
}
