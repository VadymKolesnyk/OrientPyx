using OrientPyx.BusinessLogic.Models;
using OrientPyx.Tests.Support;
using static OrientPyx.Tests.Core.Undo.UndoKit;

namespace OrientPyx.Tests.Core;

/// <summary>«Змінити порядок груп»: the day's group order is stored on <c>GroupDaySettings.Order</c>, the grid and the day
/// lists follow it, another day keeps its own, and the change is one undoable step.</summary>
[Collection(AppCollection.Name)]
public sealed class GroupOrderTests
{
    private static async Task<IReadOnlyList<string>> DayGroupNamesAsync() =>
        (await Editor.GetGroupDayRowsAsync()).Select(r => r.Name).ToList();

    [Fact]
    public async Task ReorderIsStoredFollowedAndUndoable()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("grp_order"), dayCount: 2);
        await c.SelectAsync();
        var a = await Editor.AddGroupToDayAsync("Ж10");
        var b = await Editor.AddGroupToDayAsync("Ж12");
        var d = await Editor.AddGroupToDayAsync("Ч21");
        Assert.Equal(["Ж10", "Ж12", "Ч21"], await DayGroupNamesAsync());

        var step = await StepAsync(() => Editor.ReorderDayGroupsAsync([d.GroupId, a.GroupId, b.GroupId]));
        Assert.Equal(["Ч21", "Ж10", "Ж12"], await DayGroupNamesAsync());
        Assert.Equal(["Ч21", "Ж10", "Ж12"],
            (await Editor.GetGroupsForDayAsync(c.Day(1).Id)).Select(g => g.Name).ToList());
        Assert.Equal([1, 2, 3],
            (await Store.GetGroupDaySettingsAsync(c.Folder, c.Day(1).Id)).Select(s => s.Order).ToList());

        // A partial list puts the listed groups first; the rest keep their order after them.
        await Editor.ReorderDayGroupsAsync([b.GroupId]);
        Assert.Equal(["Ж12", "Ч21", "Ж10"], await DayGroupNamesAsync());

        await RevertExpectAsync(await StepAsync(() => Editor.ReorderDayGroupsAsync([a.GroupId, b.GroupId, d.GroupId])),
            UndoRevertStatus.Done);
        Assert.Equal(["Ж12", "Ч21", "Ж10"], await DayGroupNamesAsync());

        await RevertExpectAsync(step, UndoRevertStatus.Conflict, "the order changed since the step");
    }
}
