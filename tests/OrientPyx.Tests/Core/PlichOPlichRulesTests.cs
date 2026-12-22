using PlichOPlich.Rules;

namespace OrientPyx.Tests.Core;

/// <summary>The pure rules of the «Пліч-о-пліч» plugin: group names, points by place, the admission check (with the
/// control examples of the checklist) and the team scoring.</summary>
public sealed class PlichOPlichRulesTests
{
    // ── group names

    [Theory]
    [InlineData("Ч5-6", Sex.Male, "5-6", AgeGroup.Grades5To9)]
    [InlineData("ж 7–8", Sex.Female, "7-8", AgeGroup.Grades5To9)]
    [InlineData("Ч9", Sex.Male, "9", AgeGroup.Grades5To9)]
    [InlineData(" Ж 9 - 10 ", Sex.Female, "9-10", AgeGroup.Grades9To12)]
    [InlineData("ч11—12", Sex.Male, "11-12", AgeGroup.Grades9To12)]
    public void Classify_ReadsStrictNames(string name, Sex protocol, string section, AgeGroup age) =>
        Assert.Equal(new GroupClass(protocol, section, age), GroupNames.Classify(name));

    [Theory]
    [InlineData("Ч21")]
    [InlineData("М5-6")]
    [InlineData("Учні 5-6")]
    [InlineData("Ч9-12")]
    [InlineData("")]
    [InlineData(null)]
    public void Classify_RejectsOtherNames(string? name) => Assert.Null(GroupNames.Classify(name));

    [Theory]
    [InlineData("5-6", "5-6", AgeGroup.Grades5To9)]
    [InlineData("Мікс 7–8", "7-8", AgeGroup.Grades5To9)]
    [InlineData("MIX9", "9", AgeGroup.Grades5To9)]
    [InlineData("11 - 12", "11-12", AgeGroup.Grades9To12)]
    public void ClassifyRelay_ReadsGroupsWithoutAProtocol(string name, string section, AgeGroup age) =>
        Assert.Equal(new GroupClass(null, section, age), GroupNames.ClassifyRelay(name));

    [Theory]
    [InlineData("Ч5-6")]
    [InlineData("Мікс")]
    [InlineData("5-9")]
    [InlineData(null)]
    public void ClassifyRelay_RejectsOtherNames(string? name) => Assert.Null(GroupNames.ClassifyRelay(name));

    [Fact]
    public void RelayTeam_NeedsTwoRunnersAndAGirl()
    {
        Assert.Empty(Admission.RelayTeam("T", [Kid("5-6", "Ч", 5), Kid("5-6", "Ж", 5)]));
        Assert.Empty(Admission.RelayTeam("T", [Kid("5-6", "Ж", 5), Kid("5-6", "Ж", 5)]));      // a girl for the boy
        Assert.Equal(["issue.relayNoGirl"], Keys(Admission.RelayTeam("T", [Kid("5-6", "Ч", 5), Kid("5-6", "Ч", 5)])));
        Assert.Equal(["issue.relayRunners"], Keys(Admission.RelayTeam("T", [Kid("5-6", "Ж", 5)])));
        Assert.Equal(["issue.manyRelayTeams"], Keys(Admission.RelayTeamCount(["5-6", "5-6", "5-6", "9", "9"])));
    }

    [Theory]
    [InlineData("5-9", AgeGroup.Grades5To9)]
    [InlineData("9 – 12", AgeGroup.Grades9To12)]
    public void ParseAge(string text, AgeGroup age) => Assert.Equal(age, GroupNames.ParseAge(text));

    [Theory]
    [InlineData("Ч", Sex.Male)]
    [InlineData("ж", Sex.Female)]
    [InlineData("x", null)]
    [InlineData(null, null)]
    public void SexOf(string? value, Sex? sex) => Assert.Equal(sex, Fields.SexOf(value));

    [Theory]
    [InlineData("7", 7)]
    [InlineData("7-А", 7)]
    [InlineData(" 11 клас", 11)]
    [InlineData("сьомий", null)]
    [InlineData(null, null)]
    public void GradeOf(string? value, int? grade) => Assert.Equal(grade, Fields.GradeOf(value));

    // ── points

    [Theory]
    [InlineData(1, 100)]
    [InlineData(2, 95)]
    [InlineData(3, 90)]
    [InlineData(4, 85)]
    [InlineData(5, 84)]
    [InlineData(10, 79)]
    [InlineData(88, 1)]
    [InlineData(89, 0)]
    [InlineData(120, 0)]
    public void Points_DefaultTable(int place, int points) =>
        Assert.Equal(points, PlacePoints.For(place, PlacePoints.Default, PlacePoints.DefaultStep));

    [Fact]
    public void Points_EditedTableAndStep()
    {
        var table = TableValue.FromRows(PlacePoints.Columns, ["1", "50"], ["2", "40"], ["3", "35"]);
        Assert.Equal(50m, PlacePoints.For(1, table, 2m));
        Assert.Equal(35m, PlacePoints.For(3, table, 2m));
        Assert.Equal(31m, PlacePoints.For(5, table, 2m));
        Assert.Equal(0m, PlacePoints.For(40, table, 2m));
    }

    [Fact]
    public void Points_GapsAndBlankTable()
    {
        var gaps = TableValue.FromRows(PlacePoints.Columns, ["1", "100"], ["5", "80"], ["x", "7"]);
        Assert.Equal(99m, PlacePoints.For(2, gaps, 1m));    // from place 1 minus the step
        Assert.Equal(78m, PlacePoints.For(7, gaps, 1m));
        Assert.Equal(100m, PlacePoints.For(1, TableValue.Empty, 1m));   // blank → the default table
        Assert.Equal(84m, PlacePoints.For(5, null, 1m));
    }

    // ── admission: a child

    private static Entry Kid(string group, string gender, int? grade, string name = "") =>
        new(name, group, GroupNames.Classify(group), Fields.SexOf(gender), grade);

    private static string[] Keys(IEnumerable<Issue> issues) => issues.Select(i => i.Key).ToArray();

    [Fact]
    public void Child_GirlInBoysProtocolIsFine() => Assert.Empty(Admission.Child(Kid("Ч5-6", "Ж", 6)));

    [Fact]
    public void Child_BoyInGirlsProtocol() =>
        Assert.Equal(["issue.boyInGirls"], Keys(Admission.Child(Kid("Ж5-6", "Ч", 6))));

    [Theory]
    [InlineData("Ч9", 7, true)]       // п. 1.7: 7–8 may run in the 9th-grade group
    [InlineData("Ч9", 8, true)]
    [InlineData("Ч9-10", 9, true)]    // п. 1.3: a 9th-grader in 9–12 is in 9-10
    [InlineData("Ч7-8", 6, false)]    // older group — not admitted
    [InlineData("Ч5-6", 7, false)]    // younger group — not admitted
    [InlineData("Ч9-10", 8, false)]   // 7–8 cannot run in 9–12
    [InlineData("Ч11-12", 9, false)]
    public void Child_GradeAgainstGroup(string group, int grade, bool ok) =>
        Assert.Equal(ok, Admission.Child(Kid(group, "Ч", grade)).Count == 0);

    [Fact]
    public void Child_MissingFieldsAndYoungGrade()
    {
        Assert.Equal(["issue.noGender", "issue.noGrade"], Keys(Admission.Child(Kid("Ч5-6", "", null))));
        Assert.Equal(["issue.gradeTooLow"], Keys(Admission.Child(Kid("Ч5-6", "Ч", 4))));
        Assert.Equal(["issue.unknownGroup"], Keys(Admission.Child(Kid("Ч21", "Ч", 6))));
    }

    // ── admission: a team (the control examples of the checklist)

    private static List<Entry> Section(string section, int count, int girls, int grade)
    {
        var list = new List<Entry>();
        for (var i = 0; i < count; i++)
            list.Add(Kid((i < girls ? "Ж" : "Ч") + section, i < girls ? "Ж" : "Ч", grade, $"{section}-{i}"));
        return list;
    }

    [Fact]
    public void Team_2_2_2_IsFine() =>
        Assert.Empty(Admission.Team(AgeGroup.Grades5To9,
            [.. Section("5-6", 2, 1, 5), .. Section("7-8", 2, 1, 7), .. Section("9", 2, 1, 9)]));

    [Fact]
    public void Team_2_2_Senior_IsFine() =>
        Assert.Empty(Admission.Team(AgeGroup.Grades9To12, [.. Section("9-10", 2, 1, 10), .. Section("11-12", 2, 1, 11)]));

    [Fact]
    public void Team_4_4_0_MissesThe9thGradeGroup() =>
        Assert.Equal(["issue.noSection"],
            Keys(Admission.Team(AgeGroup.Grades5To9, [.. Section("5-6", 4, 1, 5), .. Section("7-8", 4, 1, 7)])));

    [Fact]
    public void Team_4_0_Senior_Misses11_12() =>
        Assert.Equal(["issue.noSection"], Keys(Admission.Team(AgeGroup.Grades9To12, Section("9-10", 4, 1, 10))));

    [Fact]
    public void Team_4_2_2_With78In9thGroup_IsAtTheLimit()
    {
        // 4 in 5-6; 2 in 7-8; 2 more 7–8 graders in the 9th-grade group → four 7–8 graders, п. 1.6 kept.
        Entry[] team = [.. Section("5-6", 4, 1, 5), .. Section("7-8", 2, 1, 7), .. Section("9", 2, 1, 8)];
        Assert.Empty(Admission.Team(AgeGroup.Grades5To9, team));

        Entry[] five = [.. team, Kid("Ч9", "Ч", 7, "extra")];
        Assert.Contains("issue.many78", Keys(Admission.Team(AgeGroup.Grades5To9, five)));
    }

    [Fact]
    public void Team_CompositionWarnings()
    {
        Entry[] team =
        [
            .. Section("9-10", 1, 1, 10),             // one person
            .. Section("11-12", 5, 0, 11),            // five, no girl
        ];
        var keys = Keys(Admission.Team(AgeGroup.Grades9To12, team));
        Assert.Contains("issue.fewInSection", keys);
        Assert.Contains("issue.manyInSection", keys);
        Assert.Contains("issue.noGirl", keys);
        Assert.DoesNotContain("issue.noBoy", keys);

        var girlsOnly = Keys(Admission.Team(AgeGroup.Grades9To12, [.. Section("9-10", 2, 2, 10), .. Section("11-12", 2, 2, 11)]));
        Assert.Equal(["issue.noBoy"], girlsOnly);
    }

    [Fact]
    public void Team_TooMany() =>
        Assert.Contains("issue.tooMany", Keys(Admission.Team(AgeGroup.Grades9To12,
            [.. Section("9-10", 4, 1, 10), .. Section("11-12", 4, 1, 11), Kid("Ж11-12", "Ж", 12, "ninth")])));

    // ── team scoring

    [Fact]
    public void Best_TakesTheTopResultsAndPadsWithZeros()
    {
        Scored[] results = [new("A", "Ч9-10", 3, 90), new("B", "Ж9-10", 1, 100), new("C", "Ч11-12", 5, 84)];
        var best = TeamScoring.Best(results, 4);
        Assert.Equal(["B", "A", "C", null], best.Select(r => r?.Name));
        Assert.Equal(274m, best.Sum(r => r?.Points ?? 0));
    }

    private sealed record T(string Name, decimal Total, int[] Places, bool Out = false);

    [Fact]
    public void Rank_ByTotalThenFirstPlacesThenShared()
    {
        T[] teams =
        [
            new("Low", 100, [1]),
            new("TwoSeconds", 190, [2, 2]),
            new("FirstAndThird", 190, [1, 3]),
            new("Twin1", 150, [2, 4]),
            new("Twin2", 150, [4, 2]),
            new("Out", 999, [1, 1], Out: true),
        ];
        var ranked = TeamScoring.Rank(teams, t => t.Total, t => t.Places, t => t.Out);
        Assert.Equal(["FirstAndThird", "TwoSeconds", "Twin1", "Twin2", "Low", "Out"], ranked.Select(r => r.Team.Name));
        Assert.Equal([1, 2, 3, 3, 5, (int?)null], ranked.Select(r => r.Place));
    }
}
