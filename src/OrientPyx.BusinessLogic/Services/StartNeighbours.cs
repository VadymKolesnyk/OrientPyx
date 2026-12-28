using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// «Аналіз старту»: finds the competitors of a group who start one right after the other and share a region, a club
/// or a ДЮСШ — what the draw's «Рознесення (не підряд)» tries to avoid.
/// </summary>
public static class StartNeighbours
{
    /// <summary>The member's value of <paramref name="field"/>; empty for <see cref="StartNeighbourField.None"/>.</summary>
    public static string ValueOf(StartOrderMember member, StartNeighbourField field) => field switch
    {
        StartNeighbourField.Region => member.RegionName,
        StartNeighbourField.Club => member.ClubName,
        StartNeighbourField.Dussh => member.DusshName,
        _ => string.Empty,
    };

    /// <summary>
    /// For every member of <paramref name="order"/>: whether it shares <paramref name="field"/> with the member right
    /// before it. Member <c>i</c> starts at <c>slots[i]</c> (ascending); a member past the last slot has no start. A blank
    /// value matches nobody, and members starting at the same moment (a mass start) do not follow one another.
    /// </summary>
    public static IReadOnlyList<bool> MatchesPrevious(
        IReadOnlyList<StartOrderMember> order, IReadOnlyList<TimeSpan> slots, StartNeighbourField field)
    {
        var result = new bool[order.Count];
        if (field == StartNeighbourField.None)
            return result;

        for (var i = 1; i < order.Count && i < slots.Count; i++)
        {
            var key = TextKey.Of(ValueOf(order[i], field));
            result[i] = key.Length > 0
                        && slots[i] != slots[i - 1]
                        && key == TextKey.Of(ValueOf(order[i - 1], field));
        }
        return result;
    }
}
