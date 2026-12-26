using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Shared;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// One SPORTident station serves one read-out: the newest watch would silently take the cards from the others (from the
/// finish, above all). So of the finish, «Чіпи» and «Здача чіпів» only one reads from the station; a paused one still
/// holds it. Reading from files needs no such rule — every read-out has its own file and its own watch.
/// </summary>
public static class StationUse
{
    /// <summary>The title of the read-out that holds the station against one about to start; null when it is free.</summary>
    public static string? Holder(IBackgroundActivityService activities, ReadoutSourceViewModel source) =>
        MoreImportantThan(-1, activities, source);

    /// <summary>
    /// The title of the read-out <paramref name="own"/> gives way to when the source is switched to the station while
    /// several read from files: the finish stays, then «Чіпи», then «Здача чіпів». Null when it may go on.
    /// </summary>
    public static string? GivesWayTo(IBackgroundActivity own, IBackgroundActivityService activities, ReadoutSourceViewModel source) =>
        MoreImportantThan(Rank(own), activities, source);

    /// <summary>Says which read-out has to be stopped first.</summary>
    public static void Explain(IToastService toasts, ILocalizationService localization, string holder) =>
        toasts.Show(localization.Get("StationUse.Busy.Title"),
            string.Format(localization.Get("StationUse.Busy.Message"), holder));

    private static string? MoreImportantThan(int rank, IBackgroundActivityService activities, ReadoutSourceViewModel source) =>
        source.IsStationMode ? activities.Activities.Where(a => Rank(a) > rank).MaxBy(Rank)?.Title : null;

    private static int Rank(IBackgroundActivity activity) => activity switch
    {
        FinishReadActivity => 2,
        ChipAutoReadActivity => 1,
        ChipReturnActivity => 0,
        _ => -1
    };
}
