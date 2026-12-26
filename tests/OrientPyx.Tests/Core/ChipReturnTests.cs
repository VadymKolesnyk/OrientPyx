using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>«Здача чіпів»: one return for all days, who had each chip on every day, what a read chip turns out to be.</summary>
[Collection(AppCollection.Name)]
public sealed class ChipReturnTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;
    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();
    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();

    // 7001 passes from A (day 1) to B (day 2), 7002 is free, 7009 is A's own chip on day 2.
    private static async Task<CompetitionBuilder> BuildAsync()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("chipreturn"), dayCount: 2);
        await c.AddGroupAsync("Ч21", "31");
        var a = await c.AddRunnerAsync("A", "1", "7001", "Ч21");
        var b = await c.AddRunnerAsync("B", "2", "", "Ч21");
        await c.SelectAsync();
        await Store.AddRentalChipsAsync(c.Folder,
            [new RentalChip { Number = "7001", Note = "AIR" }, new RentalChip { Number = "7002" }]);
        await Editor.SetParticipantDayChipsBatchAsync([(a.Id, c.Day(1).Id, "7001"), (a.Id, c.Day(2).Id, "7009")]);
        await Editor.SetParticipantDayChipsBatchAsync([(b.Id, c.Day(2).Id, "7001")]);
        return c;
    }

    private static async Task<ChipReturnItem> ItemAsync(string number) =>
        (await Editor.GetChipReturnsAsync()).Chips.Single(x => x.Number == number);

    [Fact]
    public async Task OneReturnCoversAllDaysAndNamesEveryHolder()
    {
        await BuildAsync();
        var before = await ItemAsync("7001");
        Assert.True(before.IsIssued);
        Assert.False(before.IsReturned);
        Assert.Equal(["A · Ч21", "B · Ч21"], before.Holders);

        var result = await Editor.ReturnChipAsync(" 7001 ");
        Assert.Equal(ChipReturnOutcome.Returned, result.Outcome);
        Assert.Equal([1, 2], result.DayNumbers);
        Assert.True((await ItemAsync("7001")).IsReturned);
    }

    [Fact]
    public async Task SecondReadKeepsTheFirstTime()
    {
        await BuildAsync();
        await Editor.ReturnChipAsync("7001");
        var first = (await ItemAsync("7001")).ReturnedAt;
        Assert.Equal(ChipReturnOutcome.AlreadyReturned, (await Editor.ReturnChipAsync("7001")).Outcome);
        Assert.Equal(0, await Editor.SetChipsReturnedAsync([(await ItemAsync("7001")).Id], returned: true));
        Assert.Equal(first, (await ItemAsync("7001")).ReturnedAt);
    }

    [Fact]
    public async Task FreeChipIsPresentAndAForeignOneChangesNothing()
    {
        await BuildAsync();
        var free = await Editor.ReturnChipAsync("7002");
        Assert.Equal(ChipReturnOutcome.NotIssued, free.Outcome);
        Assert.True((await ItemAsync("7002")).IsReturned);
        Assert.False((await ItemAsync("7002")).IsIssued);

        var own = await Editor.ReturnChipAsync("7009");
        Assert.Equal(ChipReturnOutcome.NotRental, own.Outcome);
        Assert.Equal(["", "A · Ч21"], own.Chip.Holders);

        var stranger = await Editor.ReturnChipAsync("7777");
        Assert.Equal(ChipReturnOutcome.NotRental, stranger.Outcome);
        Assert.False(stranger.Chip.IsIssued);
        Assert.Equal(2, (await Editor.GetRentalChipsAsync()).Count);
    }

    [Fact]
    public async Task EditingTheChipKeepsItsReturnAndTheMarkCanBeTakenOff()
    {
        await BuildAsync();
        await Editor.ReturnChipAsync("7001");
        var chip = (await Editor.GetRentalChipsAsync()).Single(x => x.Number == "7001");
        await Editor.UpdateRentalChipAsync(new RentalChip { Id = chip.Id, Number = "7001", Note = "SIAC" });
        Assert.True((await ItemAsync("7001")).IsReturned);

        Assert.Equal(1, await Editor.SetChipsReturnedAsync([chip.Id], returned: false));
        Assert.False((await ItemAsync("7001")).IsReturned);
    }
}
