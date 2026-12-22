using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «Мандатка» saves every cell on its own, at once with the others (a Delete, a paste or a fill over a block). A write of
/// one field must leave the others alone: each used to read the whole row and write it back, so the save of the start
/// time could bring back the chip that was just cleared — an empty table over a database with the old values.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ConcurrentFieldWritesTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    [Fact]
    public async Task FieldsOfOneRunnerSavedAtOnce_AreAllKept()
    {
        var store = Sp.GetRequiredService<IEventStore>();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("fields"));
        await c.AddGroupAsync("Ч21", "31");
        var region = new Region { Name = "Область" };
        var club = new Club { Name = "Клуб" };
        var dussh = new Dussh { Name = "ДЮСШ" };
        await store.AddRegionAsync(c.Folder, region);
        await store.AddClubAsync(c.Folder, club);
        await store.AddDusshAsync(c.Folder, dussh);
        var day = c.Day(1).Id;
        var runner = await c.AddRunnerAsync("Бігун", "1", "", "Ч21");
        await c.SelectAsync();

        for (var round = 0; round < 20; round++)
        {
            var on = round % 2 == 0;
            var chip = on ? "2001001" : "";
            TimeSpan? start = on ? new TimeSpan(10, 0, 0) : null;
            await Task.WhenAll(new Func<Task>[]
            {
                () => editor.SetParticipantDayChipAsync(runner.Id, day, chip),
                () => editor.SetParticipantDayStartTimeAsync(runner.Id, day, start),
                () => editor.SetParticipantDayOutOfCompetitionAsync(runner.Id, day, on),
                () => editor.SetParticipantRegionAsync(runner.Id, on ? region.Id : null),
                () => editor.SetParticipantClubAsync(runner.Id, on ? club.Id : null),
                () => editor.SetParticipantDusshAsync(runner.Id, on ? dussh.Id : null),
            }.Select(write => Task.Run(write)));

            var link = Assert.Single(await store.GetParticipantDaysAsync(c.Folder, day));
            Assert.Equal((round, chip, start, on), (round, link.Chip, link.StartTime, link.OutOfCompetition));
            var person = Assert.Single(await store.GetParticipantsAsync(c.Folder));
            Assert.Equal((round, on ? region.Id : null, on ? club.Id : null, on ? dussh.Id : (Guid?)null),
                (round, person.RegionId, person.ClubId, person.DusshId));
        }
    }
}
