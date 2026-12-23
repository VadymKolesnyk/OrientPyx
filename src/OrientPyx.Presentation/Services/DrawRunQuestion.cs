using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>What the user answered before a draw: run it or not, and — on a day with read-outs — for whom.</summary>
/// <param name="Missing">Set when only the units without a start time are drawn; null = everybody.</param>
public sealed record DrawRunAnswer(DrawRerun? Missing);

/// <summary>
/// The question both draw pages ask before writing start times. A day nobody has read out on asks the plain
/// «start times will be replaced»; a day with read-outs says how many there are and offers the runners without a start
/// time first — a new start changes the result of everyone whose chip has no start punch.
/// </summary>
public static class DrawRunQuestion
{
    /// <summary>Null when the user cancelled.</summary>
    public static async Task<DrawRunAnswer?> AskAsync(
        IDialogService dialogs, ILocalizationService localization, ICompetitionEditorService editor, IBusyService busy,
        Guid dayId, string plainMessageKey)
    {
        var (read, rerun) = await busy.RunAsync(async () =>
            ((await editor.GetFinishReadoutLogAsync(forDayId: dayId)).Counts.ReadOut,
                new DrawRerun(await editor.GetDrawPrepDataAsync(dayId))));

        if (read == 0)
            return await dialogs.ConfirmAsync(new ConfirmDialogViewModel(localization,
                titleKey: "Draw.Run.ConfirmTitle", messageKey: plainMessageKey,
                confirmKey: "Draw.Run.Confirm", cancelKey: "Common.Cancel"))
                ? new DrawRunAnswer(null)
                : null;

        if (rerun.Missing.Count == 0)
            return await dialogs.ConfirmAsync(new ConfirmDialogViewModel(localization,
                titleKey: "Draw.Rerun.Title", messageKey: "Draw.Rerun.MessageAll",
                confirmKey: "Draw.Rerun.All", cancelKey: "Common.Cancel") { MessageArgs = [read] })
                ? new DrawRunAnswer(null)
                : null;

        var choice = await dialogs.ChooseAsync(new ConfirmDialogViewModel(localization,
            titleKey: "Draw.Rerun.Title", messageKey: "Draw.Rerun.Message",
            confirmKey: "Draw.Rerun.Missing", cancelKey: "Common.Cancel")
        {
            AlternateKey = "Draw.Rerun.All",
            IsDestructive = false,
            MessageArgs = [read, rerun.Missing.Count]
        });
        return choice switch
        {
            ConfirmDialogResult.Confirm => new DrawRunAnswer(rerun),
            ConfirmDialogResult.Alternate => new DrawRunAnswer(null),
            _ => null
        };
    }
}
