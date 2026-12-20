using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// «Поправка часу станцій»: the day's offsets are added to the stations' times wherever a read-out is JUDGED (results,
/// finish log, splits, slip, exports, assistant). The stored read-outs stay raw; only the import's dedup, the import
/// itself and the read-out edit modal read them as they are.
/// </summary>
public sealed partial class CompetitionEditorService
{
    public async Task<ClockOffsets> GetClockOffsetsAsync(Guid dayId, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return ClockOffsets.Empty;
        var day = (await _eventStore.GetDaysAsync(FolderPath, cancellationToken)).FirstOrDefault(d => d.Id == dayId);
        return ClockOffsets.Parse(day?.ClockOffsetsJson);
    }

    public async Task SetClockOffsetsAsync(Guid dayId, ClockOffsets offsets, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(offsets);
        if (CurrentEvent is null)
            return;
        await EnsureDayEditableAsync(dayId, cancellationToken);
        await _eventStore.SetClockOffsetsAsync(FolderPath, dayId, offsets.Serialize(), cancellationToken);
    }

    // The day's read-outs as the results judge them: the stored ones shifted by the day's offsets.
    private async Task<IReadOnlyList<FinishReadout>> ReadJudgedReadoutsAsync(
        string folder, Guid dayId, CancellationToken cancellationToken)
    {
        var readouts = await _eventStore.GetFinishReadoutsAsync(folder, dayId, cancellationToken);
        var day = (await _eventStore.GetDaysAsync(folder, cancellationToken)).FirstOrDefault(d => d.Id == dayId);
        return ShiftReadouts(readouts, ClockOffsets.Parse(day?.ClockOffsetsJson));
    }

    // The day's snapshot with its read-outs shifted (the snapshot carries the day row with the offsets).
    private async Task<EventDaySnapshot> ReadJudgedSnapshotAsync(
        string folder, Guid dayId, CancellationToken cancellationToken) =>
        JudgedSnapshot(await _eventStore.GetDaySnapshotAsync(folder, dayId, cancellationToken), dayId);

    private static EventDaySnapshot JudgedSnapshot(EventDaySnapshot snapshot, Guid dayId)
    {
        var offsets = ClockOffsets.Parse(snapshot.Days.FirstOrDefault(d => d.Id == dayId)?.ClockOffsetsJson);
        return offsets.IsEmpty ? snapshot : snapshot with { FinishReadouts = ShiftReadouts(snapshot.FinishReadouts, offsets) };
    }

    private static IReadOnlyList<FinishReadout> ShiftReadouts(IReadOnlyList<FinishReadout> readouts, ClockOffsets offsets) =>
        offsets.IsEmpty ? readouts : readouts.Select(offsets.Apply).ToList();

    // A КП renamed on the «КП» page keeps its station's offset under the new code (called after the rename is stored).
    private async Task CarryClockOffsetAsync(
        ControlPoint before, ControlPoint after, CancellationToken cancellationToken)
    {
        var from = before.Code.Trim();
        var to = after.Code.Trim();
        if (before.Type != OrientPyx.Plugins.Sdk.ControlPointType.Regular || from.Length == 0 || to.Length == 0
            || string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            return;
        var day = (await _eventStore.GetDaysAsync(FolderPath, cancellationToken)).FirstOrDefault(d => d.Id == after.EventDayId);
        var offsets = ClockOffsets.Parse(day?.ClockOffsetsJson);
        if (offsets.For(from) == TimeSpan.Zero)
            return;
        await _eventStore.SetClockOffsetsAsync(
            FolderPath, after.EventDayId, offsets.Renamed(from, to).Serialize(), cancellationToken);
    }
}
