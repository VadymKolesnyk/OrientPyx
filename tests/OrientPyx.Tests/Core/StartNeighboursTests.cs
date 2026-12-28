using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>«Аналіз старту»: who starts one right after the other from the same region, club or ДЮСШ.</summary>
[Collection(AppCollection.Name)]
public sealed class StartNeighboursTests
{
    [Fact]
    public void NeighboursAreComparedByTheChosenField()
    {
        StartOrderMember[] order = [M("Київ", "A", "1"), M("Київ", "B", "1"), M("Львів", "B", "2")];
        Assert.Equal([false, true, false], Find(order, StartNeighbourField.Region));
        Assert.Equal([false, false, true], Find(order, StartNeighbourField.Club));
        Assert.Equal([false, true, false], Find(order, StartNeighbourField.Dussh));
        Assert.Equal([false, false, false], Find(order, StartNeighbourField.None));
    }

    [Fact]
    public void NamesThatLookTheSameMatchAndBlankOnesDoNot()
    {
        // «Компас» with a Latin «K», another case and a stray space.
        Assert.Equal([false, true], Find([M(club: "Компас"), M(club: " Kомпас ")], StartNeighbourField.Club));
        Assert.Equal([false, false, false], Find([M(), M(), M(club: " ")], StartNeighbourField.Club));
    }

    [Fact]
    public void OnlyDifferentStartMinutesFollowOneAnother()
    {
        StartOrderMember[] order = [M(club: "A"), M(club: "A"), M(club: "A"), M(club: "A")];
        // The first two start together, the last one has no start.
        TimeSpan[] slots = [new(11, 0, 0), new(11, 0, 0), new(11, 1, 0)];
        Assert.Equal([false, false, true, false], StartNeighbours.MatchesPrevious(order, slots, StartNeighbourField.Club));
    }

    [Fact]
    public async Task StartOrderDataCarriesTheDussh()
    {
        var sp = TestEnvironment.Instance.Services;
        var c = await CompetitionBuilder.CreateAsync(sp, TestIds.Next("startneighbours"));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч21", "31");
        var runner = await c.AddRunnerAsync("A", "1", "", "Ч21", new TimeSpan(11, 0, 0));
        await c.SelectAsync();
        var editor = sp.GetRequiredService<ICompetitionEditorService>();
        var dussh = await editor.AddDusshAsync("ДЮСШ-1");
        await editor.SetParticipantDusshAsync(runner.Id, dussh!.Id);

        var data = await editor.GetStartOrderDataAsync(c.Day(1).Id);
        Assert.Equal("ДЮСШ-1", Assert.Single(Assert.Single(data.Groups).Members).DusshName);
    }

    private static IReadOnlyList<bool> Find(StartOrderMember[] order, StartNeighbourField field) =>
        StartNeighbours.MatchesPrevious(order, order.Select((_, i) => new TimeSpan(11, i, 0)).ToList(), field);

    private static StartOrderMember M(string region = "", string club = "", string dussh = "") =>
        new(Guid.NewGuid(), null, "", "", region, club, dussh);
}
