using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.DataAccess.Persistence.Undo;
using OrientPyx.Tests.Support;
using static OrientPyx.Tests.Core.Undo.UndoKit;

namespace OrientPyx.Tests.Core.Undo;

/// <summary>
/// A step of many small saves — a range of cells cleared or pasted, each cell its own write — is put back in a few
/// SaveChanges, not one per original save: replayed save by save, the revert of a few hundred cleared cells took seconds.
/// Still exact: a row written by several saves gets its first value back, and a save that changes a column of a unique
/// index (two names swapped through a third) is replayed on its own, so the index never sees a duplicate on the way back.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class UndoRevertBatchTests
{
    [Fact]
    public async Task RangeOfSmallSaves_RevertsInFewSaves_AndRedoesExactly()
    {
        const int runners = 40;
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("undo_batch"), dayCount: 2);
        await c.AddGroupAsync("Ч21", "31");
        for (var i = 1; i <= runners; i++)
        {
            var n = i;
            await c.AddRunnerAsync($"Бігун {n:00}", n.ToString(), (10000 + n).ToString(), "Ч21",
                configure: p => p.Coach = $"Тренер {n}");
        }
        await Store.AddRegionAsync(c.Folder, new Region { Name = "Київ" });
        await Store.AddRegionAsync(c.Folder, new Region { Name = "Львів" });
        await c.SelectAsync(1);
        var initial = await EventDbDump.TakeAsync(c.Folder);

        var step = await StepAsync(async () =>
        {
            foreach (var p in await Store.GetParticipantsAsync(c.Folder))
            {
                p.Coach = "";
                await Store.UpdateParticipantAsync(c.Folder, p);
                p.Note = "очищено";
                await Store.UpdateParticipantAsync(c.Folder, p); // the same row, a later save
            }
            foreach (var link in await Store.GetParticipantDaysAsync(c.Folder, c.Day(1).Id))
            {
                link.Chip = "";
                await Store.UpdateParticipantDayAsync(c.Folder, link);
            }
            var regions = (await Store.GetRegionsAsync(c.Folder)).ToDictionary(r => r.Name);
            var (kyiv, lviv) = (regions["Київ"], regions["Львів"]);
            kyiv.Name = "~";
            await Store.UpdateRegionAsync(c.Folder, kyiv);
            lviv.Name = "Київ";
            await Store.UpdateRegionAsync(c.Folder, lviv);
            kyiv.Name = "Львів";
            await Store.UpdateRegionAsync(c.Folder, kyiv);
        });
        var edited = await EventDbDump.TakeAsync(c.Folder);
        Assert.NotEqual(initial, edited);

        var outcome = await RevertAsync(step);
        Assert.True(outcome.Result.Status == UndoRevertStatus.Done, Describe(outcome.Result));
        Assert.Equal(initial, await EventDbDump.TakeAsync(c.Folder));
        // 3 runners' saves × 40 + 3 renames: the renames one by one, everything else together.
        var saves = SavesOf(c.Folder, outcome.RevertStepId);
        Assert.True(saves <= 5, $"the revert of {3 * runners + 3} saves took {saves} SaveChanges");

        var redo = await RevertAsync(outcome.RevertStepId);
        Assert.True(redo.Result.Status == UndoRevertStatus.Done, Describe(redo.Result));
        Assert.Equal(edited, await EventDbDump.TakeAsync(c.Folder));
    }

    // Every SaveChanges of a step is one change set in the journal (the revert is journalled under its own step).
    private static int SavesOf(string folder, Guid step)
    {
        Assert.Equal(UndoLookup.Found, UndoJournal.Shared.Find(folder, step, owner: null, out var record));
        return UndoJournal.Shared.SetsOf(record!).Count;
    }
}
