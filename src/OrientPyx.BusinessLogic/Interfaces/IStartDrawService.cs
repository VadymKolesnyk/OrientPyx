using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// Performs the start draw (жеребкування) for a competition day: turns the prepared start groups into a
/// concrete start time per competitor. Pure domain logic — no database, files or UI — so the same draw can
/// be previewed in the page and then saved. Implements the standard orienteering draw: a random order
/// inside each group, with the option to keep competitors who share a chosen attribute (region / club /
/// team) off consecutive start slots.
/// </summary>
public interface IStartDrawService
{
    /// <summary>
    /// Draws start times for every member of every supplied start group. Each start group is an ordered
    /// sequence of groups whose members start one after another from <paramref name="globalStart"/> with
    /// <paramref name="interval"/> between consecutive slots; start groups are independent of one another
    /// (they all begin at <paramref name="globalStart"/> on their own start lane).
    ///
    /// Within a single group the members are shuffled randomly. When <paramref name="separation"/> is not
    /// <see cref="DrawSeparationField.None"/>, the order is then adjusted so that no two consecutive
    /// competitors share that attribute where it can be avoided (the next differing competitor is pulled
    /// forward). A blank attribute value never collides with anything.
    ///
    /// Returns one assignment per member across all groups. The order of groups inside a start group is
    /// taken as given (the page lets the user arrange it); only the order of members inside each group is
    /// drawn here.
    /// </summary>
    /// <param name="startGroups">
    /// The start groups, each a list of <see cref="DrawGroup"/> in the order they run on that start lane.
    /// </param>
    /// <param name="globalStart">Time of day the first competitor in each start group starts.</param>
    /// <param name="interval">Gap between consecutive start slots.</param>
    /// <param name="separation">Which attribute to keep off consecutive slots (or none).</param>
    /// <param name="groupGap">
    /// Number of empty start slots (minutes, at the interval) left after each group before the next group on
    /// the same start lane begins. 0 packs groups back-to-back; no gap is left after the last group in a lane.
    /// </param>
    /// <param name="seed">Optional fixed seed for a reproducible draw; null uses a random seed.</param>
    /// <param name="considerPreviousDays">
    /// When true, the members' <see cref="DrawParticipant.History"/> steers the order: the draw avoids the same
    /// first/last starter and the same neighbour pairs as on the earlier days and balances every member's
    /// position over the competition. Still random — several candidate orders are drawn and the one repeating
    /// the least is kept. Has no effect on a group where nobody has a history.
    /// </param>
    /// <param name="ratings">Seeding for the whole draw: rank per link id (smaller = stronger). Individual groups then
    /// start the unrated and the unseeded first by the ordinary draw and the seeded last, the best at the very end; null =
    /// no seeding (the draw is exactly the same as without this parameter).</param>
    /// <param name="seedCount">How many of the best rated per group to seed; null = all rated.</param>
    IReadOnlyList<DrawStartAssignment> Draw(
        IReadOnlyList<IReadOnlyList<DrawGroup>> startGroups,
        TimeSpan globalStart,
        TimeSpan interval,
        DrawSeparationField separation,
        int groupGap = 0,
        int? seed = null,
        bool considerPreviousDays = false,
        IReadOnlyDictionary<Guid, double>? ratings = null,
        int? seedCount = null);

    /// <summary>
    /// Classic per-group draw: each group is drawn independently with its OWN start time and interval. Within
    /// a group the members are shuffled (then separated by <paramref name="separation"/> exactly as in
    /// <see cref="Draw"/>) and laid out from the group's start with its interval. Groups do not affect one
    /// another's timing — the caller is responsible for choosing starts/intervals that don't overlap.
    /// </summary>
    /// <param name="groups">The groups to draw, each with its own start time and interval.</param>
    /// <param name="separation">Which attribute to keep off consecutive slots within a group (or none).</param>
    /// <param name="seed">Optional fixed seed for a reproducible draw; null uses a random seed.</param>
    /// <param name="considerPreviousDays">Take the previous days' start positions into account, as in
    /// <see cref="Draw"/>.</param>
    IReadOnlyList<DrawStartAssignment> DrawClassic(
        IReadOnlyList<ClassicDrawGroup> groups,
        DrawSeparationField separation,
        int? seed = null,
        bool considerPreviousDays = false);
}
