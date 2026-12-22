namespace OrientPyx.Plugins.Sdk;

/// <summary>What the discipline's start resolution needs to decide where a runner's time starts.</summary>
public sealed class StartContext
{
    /// <summary>The chip's own start box from the read-out; null when none was punched.</summary>
    public DateTimeOffset? ChipStart { get; init; }

    /// <summary>The assigned start (time of day, from the draw / manual entry); null when none.</summary>
    public TimeSpan? AssignedStart { get; init; }

    /// <summary>The read-out's finish time — supplies the date for <see cref="AssignedStart"/>.</summary>
    public DateTimeOffset? FinishTime { get; init; }

    /// <summary>The instant that dates <see cref="AssignedStart"/> (API 7): in a group whose time limit is 12 hours or
    /// more — the first punch, since such a run may finish a day later at a later time of day than it started; otherwise
    /// <see cref="FinishTime"/>. Null — use <see cref="FinishTime"/>.</summary>
    public DateTimeOffset? DateAnchor { get; init; }
}
