using System.Text.Encodings.Web;
using System.Text.Json;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The whole computed standing (<see cref="TeamStandingsBuilder"/>) of a two-day synthetic competition equals the approved
/// snapshot <c>Golden/team-standings.result.json</c>: individual results across the groups, a team split by «№ команди»,
/// a relay of one region and a «збірна», statuses, out-of-competition, a runner without a region, a team without a counted
/// point, a team over «Макс. учасників». A missing snapshot is written into the source <c>Golden/</c> folder (approve it by committing it); a mismatch
/// writes <c>team-standings.actual.json</c> into the test results folder — replace the golden with it when the change is
/// intended.
/// </summary>
public sealed class TeamStandingsGoldenTests
{
    private const string GoldenName = "team-standings.result.json";

    private static readonly Guid Kyiv = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid Odesa = new("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid Lviv = new("00000000-0000-0000-0000-00000000000c");
    private static readonly Guid Day1 = new("00000000-0000-0000-0000-0000000000d1");
    private static readonly Guid Day2 = new("00000000-0000-0000-0000-0000000000d2");
    private static readonly Guid M21 = new("00000000-0000-0000-0000-000000000021");
    private static readonly Guid W21 = new("00000000-0000-0000-0000-000000000022");
    private static readonly Guid Relay = new("00000000-0000-0000-0000-000000000023");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly ITestOutputHelper _output;
    private readonly Dictionary<Guid, TeamStandingsPerson> _people = [];
    private int _next;

    public TeamStandingsGoldenTests(ITestOutputHelper output) => _output = output;

    private Guid Person(string name, Guid? region, int? number = null, Sex sex = Sex.Male)
    {
        var id = new Guid(++_next, 0, 0, new byte[8]);
        var regionName = region == Kyiv ? "м.Київ" : region == Odesa ? "Одеська" : region == Lviv ? "Львівська" : "";
        _people[id] = new TeamStandingsPerson(id, name, 1990 + _next, region, regionName, null, "", null, "", number, sex);
        return id;
    }

    private static TeamStandingsEntry Ok(Guid person, int place, decimal points, bool outOfCompetition = false) =>
        new(person, place, FinishStatus.Ok, points, outOfCompetition);

    private static TeamStandingsEntry Status(Guid person, FinishStatus status) => new(person, null, status, null, false);

    private static TeamStandingsSection Individual(Guid group, string name, params TeamStandingsEntry[] entries) =>
        new(group, name, CompetitorModel.Individual, HasPointsRule: true, entries, []);

    private static TeamStandingsSection Relays(Guid group, string name, params TeamStandingsTeamEntry[] teams) =>
        new(group, name, CompetitorModel.TeamWithLegs, HasPointsRule: true, [], teams);

    private static TeamStandingsTeamEntry RelayTeam(string name, int number, int place, decimal points, params Guid[] members) =>
        new(name, number, place, points, FinishStatus.Ok, false, members);

    [Fact]
    public async Task TwoDayStanding_MatchesTheApprovedSnapshot()
    {
        var k1 = Person("Київ Один", Kyiv); var k2 = Person("Київ Два", Kyiv);
        var k3 = Person("Київ Три", Kyiv, number: 2); var k4 = Person("Київ Чотири", Kyiv, sex: Sex.Female);
        var o1 = Person("Одеса Один", Odesa); var o2 = Person("Одеса Два", Odesa); var o3 = Person("Одеса Три", Odesa);
        var l1 = Person("Львів Один", Lviv); var l2 = Person("Львів Два", Lviv, sex: Sex.Female);
        var nobody = Person("Без регіону", null);
        var guest = Person("Гість П/К", Lviv);
        var data = new TeamStandingsData(
        [
            new TeamStandingsDayData(Day1, 1, null,
            [
                Individual(M21, "Ч21Е", Ok(k1, 1, 100), Ok(o1, 2, 90), Ok(k2, 3, 80), Ok(l1, 4, 70), Ok(k3, 5, 60),
                    Ok(nobody, 6, 50), Status(o2, FinishStatus.Dsq)),
                Individual(W21, "Ж21Е", Ok(k4, 1, 100), Ok(l2, 2, 90), Ok(guest, 3, 85, outOfCompetition: true)),
                Relays(Relay, "Ч21",
                    RelayTeam("м.Київ", 1, 1, 300, k1, k2),
                    RelayTeam("Збірна", 2, 2, 250, k3, o1),
                    RelayTeam("Одеська", 3, 3, 200, o2, o3)),
            ]),
            new TeamStandingsDayData(Day2, 2, null,
            [
                Individual(M21, "Ч21Е", Ok(o1, 1, 100), Ok(k1, 2, 90), Ok(l1, 3, 80), Status(k2, FinishStatus.Dnf)),
                Individual(W21, "Ж21Е", Ok(l2, 1, 100), Ok(k4, 2, 90)),
            ]),
        ],
        [new(M21, "Ч21Е", 0), new(W21, "Ж21Е", 1), new(Relay, "Ч21", 2)],
        _people,
        ProtocolOfficialsData.None);
        var standing = new TeamStanding
        {
            Name = "Golden",
            GroupIds = [M21, W21, Relay],
            Days = [new TeamStandingDay { DayId = Day1, DayNumber = 1 }, new TeamStandingDay { DayId = Day2, DayNumber = 2 }],
            IndividualCount = 2,
            TeamResultCount = 1,
            TieBreak = TeamTieBreak.PlacesSequence,
            // Every region has three people: Kyiv and Odesa are kept in («поза конкурсом» ticked off), Lviv is out.
            MaxMembers = 2,
            OversizedInCompetition = [Kyiv.ToString("N"), Odesa.ToString("N")],
        };

        var result = new TeamStandingsBuilder().Build(standing, data);
        var actual = Snapshot(result).ReplaceLineEndings("\n");

        var golden = Path.Combine(AppContext.BaseDirectory, "Golden", GoldenName);
        if (!File.Exists(golden))
        {
            var source = Path.Combine(TestEnvironment.RepoRoot, "tests", "OrientPyx.Tests", "Golden", GoldenName);
            await File.WriteAllTextAsync(source, actual);
            _output.WriteLine($"no approved snapshot yet — written to {source}");
            return;
        }

        var expected = (await File.ReadAllTextAsync(golden)).ReplaceLineEndings("\n");
        if (expected != actual)
        {
            Directory.CreateDirectory(TestEnvironment.ResultsDir);
            var actualPath = Path.Combine(TestEnvironment.ResultsDir, "team-standings.actual.json");
            await File.WriteAllTextAsync(actualPath, actual);
            Assert.Fail($"The team standing differs from {golden} — actual written to {actualPath}");
        }
    }

    /// <summary>Everything the page and the documents show, without ids.</summary>
    private static string Snapshot(TeamStandingResult result)
    {
        var dayNumber = result.Days.ToDictionary(d => d.DayId, d => d.Number);
        var shape = new
        {
            Days = result.Days.Select(d => d.Number),
            Teams = result.Teams.Select(t => new
            {
                Team = t.Name,
                t.Place,
                t.OutOfCompetition,
                t.Total,
                t.DayTotals,
                Members = t.Members.Select(m => new
                {
                    m.FullName,
                    m.BirthYear,
                    Days = m.Days.Select(c => c is null ? null : new
                    {
                        c.Group,
                        c.Place,
                        Status = c.Status.ToString(),
                        c.Points,
                        c.OutOfCompetition,
                        c.Counted,
                        c.TeamShare,
                    }),
                }),
                TeamResults = t.TeamResults.Select(r => new
                {
                    Day = dayNumber[r.DayId],
                    r.Group,
                    r.Name,
                    r.Number,
                    r.Place,
                    r.Points,
                    r.Counted,
                }),
            }),
            MixedTeams = result.MixedTeams.Select(m => new
            {
                Day = dayNumber[m.DayId],
                m.Group,
                m.Name,
                m.Number,
                m.Place,
                m.Points,
                m.Teams,
            }),
            Warnings = result.Warnings.Select(w => new { Kind = w.Kind.ToString(), w.Subject, w.DayNumber, w.Count }),
        };
        return JsonSerializer.Serialize(shape, Json) + "\n";
    }
}
