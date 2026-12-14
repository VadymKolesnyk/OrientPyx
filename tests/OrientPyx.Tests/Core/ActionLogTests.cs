using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «Довідка → Журнал дій»: every committed write to event.db is appended to the competition's action-log.jsonl (with or
/// without an undo step), and the editor reads it back newest first with ids resolved to names.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ActionLogTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    [Fact]
    public async Task AddEditDelete_AreLoggedWithNamesAndOldValues()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("actlog"));
        await c.AddGroupAsync("Ч21", "31 32");
        var runner = await c.AddRunnerAsync("Бігун", "7", "1001", "Ч21", new TimeSpan(10, 0, 0));

        await c.UpdateLinkAsync("Бігун", 1, l => l.Chip = "2002");
        runner.FullName = "Бігун Новий";
        await Store.UpdateParticipantAsync(c.Folder, runner);
        await Store.DeleteParticipantAsync(c.Folder, runner.Id);

        await c.SelectAsync();
        var log = await Editor.GetActionLogAsync(1000);

        // Newest first: the deletion keeps the old name.
        var deleted = log.First(i => i.Entity == nameof(Participant) && i.Kind == ActionLogChangeKind.Deleted);
        Assert.Equal("7 Бігун Новий", deleted.Subject);

        var renamed = log.Single(i => i.Entity == nameof(Participant) && i.Kind == ActionLogChangeKind.Modified
                                      && i.Fields.Any(f => f.Name == nameof(Participant.FullName)));
        var field = renamed.Fields.Single(f => f.Name == nameof(Participant.FullName));
        Assert.Equal(("Бігун", "Бігун Новий"), (field.Before, field.After));

        // A day row is named after its participant (by id, under the name the log saw last), its day known.
        var chip = log.Single(i => i.Entity == nameof(ParticipantDay) && i.Kind == ActionLogChangeKind.Modified
                                   && i.Fields.Any(f => f.Name == nameof(ParticipantDay.Chip)));
        Assert.Equal("7 Бігун Новий", chip.Subject);
        Assert.Equal(1, chip.DayNumber);
        Assert.Contains(chip.Fields, f => f is { Name: nameof(ParticipantDay.Chip), Before: "1001", After: "2002" });

        Assert.Contains(log, i => i.Entity == nameof(Group) && i.Kind == ActionLogChangeKind.Added && i.Subject == "Ч21");
        // No internal id reaches the screen: not as a value, not as a subject.
        Assert.DoesNotContain(log, i => Guid.TryParse(i.Subject, out _)
                                        || i.Fields.Any(f => Guid.TryParse(f.Before, out _) || Guid.TryParse(f.After, out _)));
        Assert.DoesNotContain(log.SelectMany(i => i.Fields), f => f.Name is "Id" or "EventDayId");
        Assert.True(log.Zip(log.Skip(1)).All(p => p.First.Sequence > p.Second.Sequence));
    }
}
