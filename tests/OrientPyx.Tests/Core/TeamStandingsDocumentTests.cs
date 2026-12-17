using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The two team-standing documents (<see cref="TeamStandingsDocumentBuilder"/>) and the regulations' templates
/// (<see cref="TeamStandingTemplates"/>).
/// </summary>
public sealed class TeamStandingsDocumentTests
{
    private static readonly Guid Day1 = Guid.NewGuid();
    private static readonly Guid Day2 = Guid.NewGuid();

    private static readonly TeamStandingsLabels Labels = new(
        "Підсумковий", "Командний", "№", "Команда", "Очки", "Місце", "Прізвище, ім'я", "Рік", "Сума", "День {0}", "День {0} ({1})",
        "Гр.", "М", "Очки", "Разом", "ГС", "ГСек", "Журі", "П/З", "Згенеровано", "Сторінка");

    private static readonly TeamStandingsHeader Header = new("Орг", "Змагання", "", "01.07.2026", "", "Київ");

    // As the builder orders them: м.Київ 1 — first; Львівська — no counted point; Одеська — out of competition (too many
    // members), at the end.
    private static TeamStandingResult Result()
    {
        var kyiv = new TeamKey(Guid.NewGuid(), "м.Київ", 1);
        var odesa = new TeamKey(Guid.NewGuid(), "Одеська", null);
        var lviv = new TeamKey(Guid.NewGuid(), "Львівська", null);
        TeamStandingCell Cell(string group, int place, decimal points, bool counted) =>
            new(group, place, FinishStatus.Ok, points, false, counted);
        return new TeamStandingResult(
            [new TeamStandingColumnDay(Day1, 1, new DateTimeOffset(2026, 7, 3, 0, 0, 0, TimeSpan.Zero)), new TeamStandingColumnDay(Day2, 2, null)],
            [
                new TeamStandingTeam(kyiv, 1, 175.5m, [100.5m, 75m],
                [
                    new TeamStandingMember(Guid.NewGuid(), "Петренко Петро", 2001,
                        [Cell("Ч21Е", 1, 100.5m, true), new TeamStandingCell("Ч21", 1, FinishStatus.Ok, 15m, false, true, TeamShare: true)]),
                    new TeamStandingMember(Guid.NewGuid(), "Іваненко Іван", 2002,
                        [new TeamStandingCell("Ч21Е", null, FinishStatus.Mp, null, false, false), Cell("Ч21Е", 9, 20m, false)]),
                    new TeamStandingMember(Guid.NewGuid(), "Сидоренко Сидір", 2000,
                        [null, new TeamStandingCell("Ч21", 1, FinishStatus.Ok, 15m, false, true, TeamShare: true)]),
                ],
                [new TeamStandingTeamResult(Day2, CompetitorModel.TeamWithLegs, "Ч21", "Київ-1", 101, 1, 30m, true)]),
                new TeamStandingTeam(lviv, null, 0m, [0m, 0m], [], []),
                new TeamStandingTeam(odesa, null, 50m, [50m, 0m],
                    [new TeamStandingMember(Guid.NewGuid(), "Коваль Олена", 2003, [Cell("Ж21Е", 2, 50m, true), null])], [],
                    OutOfCompetition: true),
            ],
            [new TeamStandingMixedTeam(Day2, CompetitorModel.Team, "Ж21", "Збірна", null, 2, 25m, ["м.Київ 1", "Одеська"])],
            []);
    }

    private static TeamStanding Standing(TeamStandingDocumentKind kind) => new() { Name = "КЧУ (дорослі)", Document = kind };

    [Fact]
    public void Summary_ARowPerTeam_DaySums_Total_Place_OutOfCompetition()
    {
        var doc = TeamStandingsDocumentBuilder.BuildSummary(Standing(TeamStandingDocumentKind.Summary), Result(), Header, ProtocolOfficialsData.None, Labels);

        Assert.Equal("Підсумковий", doc.Title);
        Assert.Equal("КЧУ (дорослі)", doc.FilterSummary);
        Assert.Equal(["№", "Команда", "03.07", "День 2", "Очки", "Місце"], doc.ColumnHeaders);
        var rows = Assert.Single(doc.Sections).Rows;
        Assert.Equal(["1", "м.Київ 1", "100.50", "75.00", "175.50", "1"], rows[0].Cells);
        Assert.Equal(["2", "Львівська", "0.00", "0.00", "0.00", ""], rows[1].Cells);     // no counted point: no place
        Assert.Equal(["3", "Одеська", "50.00", "0.00", "50.00", "П/К"], rows[2].Cells);   // out of competition: last
        Assert.NotNull(doc.Footer);
    }

    [Fact]
    public void List_ABlockPerTeam_Members_RelayShares_NotCountedDashed_TeamTotalBold()
    {
        var standing = Standing(TeamStandingDocumentKind.List);
        standing.PageFooter = false;
        var doc = TeamStandingsDocumentBuilder.BuildList(standing, Result(), Header with { Title = "Свій заголовок" }, ProtocolOfficialsData.None, Labels);

        Assert.Equal("Свій заголовок", doc.Title);
        Assert.Equal("КЧУ (дорослі)", doc.FilterSummary);
        Assert.Null(doc.Footer);
        Assert.True(doc.KeepSectionsTogether);
        Assert.Equal(["№", "Прізвище, ім'я", "Рік"], doc.LeadingColumns.Select(c => c.Caption));
        Assert.Equal(2, doc.DayBands.Count);
        Assert.StartsWith("День 1 (", doc.DayBands[0].Caption);   // «День 1 (3 липня)»: the date as the summary protocol has it
        Assert.Equal("День 2", doc.DayBands[1].Caption);
        Assert.Equal(["Гр.", "М", "Очки"], doc.DayBands[0].SubColumns);
        Assert.Equal("Сума", doc.TotalColumnHeader);
        // No «збірні» section: a mixed team gives nothing and is not printed.
        Assert.Equal(["1. м.Київ 1", "Львівська", "Одеська (П/К)"], doc.Sections.Select(s => s.GroupName));

        var kyiv = doc.Sections[0];
        Assert.Equal(["1", "Петренко Петро", "2001", "Ч21Е", "1", "100.50", "Ч21", "1", "15.00", "115.50"], kyiv.Rows[0]);
        // Points that do not count for the team — a dash (also a run without points, and a sum with nothing counted).
        Assert.Equal(["2", "Іваненко Іван", "2002", "Ч21Е", "MP", "-", "Ч21Е", "9", "-", "-"], kyiv.Rows[1]);
        Assert.Equal(["3", "Сидоренко Сидір", "2000", "", "", "", "Ч21", "1", "15.00", "15.00"], kyiv.Rows[2]);
        Assert.Equal(["", "Разом", "", "", "", "100.50", "", "", "75.00", "175.50"], kyiv.Rows[3]);
        Assert.Equal([3], kyiv.BoldRows);

        Assert.Equal(["", "Разом", "", "", "", "0.00", "", "", "0.00", "0.00"], Assert.Single(doc.Sections[1].Rows));
        Assert.Equal(["1", "Коваль Олена", "2003", "Ж21Е", "2", "50.00", "", "", "", "50.00"], doc.Sections[2].Rows[0]);
    }

    [Fact]
    public void List_OutOfCompetitionTeam_HasNoPlaceInItsCaption()
    {
        var full = Result();
        var result = full with { Teams = [full.Teams[2]] };
        var doc = TeamStandingsDocumentBuilder.BuildList(Standing(TeamStandingDocumentKind.List), result, Header, ProtocolOfficialsData.None, Labels);

        Assert.Equal("Одеська (П/К)", Assert.Single(doc.Sections).GroupName);   // out of competition: no place
    }

    [Theory]
    [InlineData(TeamStandingTemplate.KchuAdults, "Ж20,Ж21,Ж21Е,Ч20,Ч21,Ч21E,Ч21Е")]
    [InlineData(TeamStandingTemplate.KchuYouth, "Ж12,Ж14,Ж16,Ж18,Ч12,Ч14,Ч16,Ч18")]
    [InlineData(TeamStandingTemplate.KchuVeterans, "Ж105,Ж135,Ж35,Ж40,Ч165,Ч200,Ч70,МІКС 105")]
    public void Templates_PickTheirGroupsByName(TeamStandingTemplate template, string expected)
    {
        var names = new[]
        {
            "Ж12", "Ж14", "Ж16", "Ж18", "Ж20", "Ж21", "Ж21А", "Ж21Е", "Ж35", "Ж40", "Ж105", "Ж135",
            "Ч12", "Ч14", "Ч16", "Ч18", "Ч20", "Ч21", "Ч21А", "Ч21E", "Ч21Е", "Ч70", "Ч165", "Ч200",
            "МІКС 105", "OPEN", "Ч16А",
        };
        var groups = names.Select((n, i) => new TeamStandingsGroupInfo(Guid.NewGuid(), n, i)).ToList();
        var standing = new TeamStanding { MaxMembers = null, IndividualCount = 1, TeamResultCount = 1 };

        TeamStandingTemplates.Apply(standing, template, groups);

        var picked = groups.Where(g => standing.GroupIds.Contains(g.Id)).Select(g => g.Name).OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(expected.Split(',').OrderBy(n => n, StringComparer.Ordinal), picked);
        var youth = template == TeamStandingTemplate.KchuYouth;
        Assert.Equal(youth ? (12, 0, 16) : (9, 3, 12), (standing.IndividualCount, standing.TeamResultCount, standing.MaxMembers!.Value));
        Assert.Equal(youth ? TeamTieBreak.PlacesSequenceOnDay : TeamTieBreak.TeamResultsThenIndividual, standing.TieBreak);
    }

    [Fact]
    public void Kchu2026_AdultsTemplate_TakesTheEliteAndRelayGroups()
    {
        // The anonymised КЧУ 2026 entry file's relay groups: Ж/Ч 21 and 20 count for the adults, «21А» does not.
        var names = "Ж105,Ж12,Ж135,Ж14,Ж16,Ж165,Ж18,Ж20,Ж200,Ж21,Ж21А,Ч105,Ч12,Ч135,Ч14,Ч16,Ч165,Ч18,Ч20,Ч200,Ч21,Ч21А".Split(',');
        var groups = names.Select((n, i) => new TeamStandingsGroupInfo(Guid.NewGuid(), n, i)).ToList();
        var standing = new TeamStanding();

        TeamStandingTemplates.Apply(standing, TeamStandingTemplate.KchuAdults, groups);
        Assert.Equal(["Ж20", "Ж21", "Ч20", "Ч21"], groups.Where(g => standing.GroupIds.Contains(g.Id)).Select(g => g.Name));

        TeamStandingTemplates.Apply(standing, TeamStandingTemplate.KchuVeterans, groups);
        Assert.Equal(["Ж105", "Ж135", "Ж165", "Ж200", "Ч105", "Ч135", "Ч165", "Ч200"],
            groups.Where(g => standing.GroupIds.Contains(g.Id)).Select(g => g.Name));
    }
}
