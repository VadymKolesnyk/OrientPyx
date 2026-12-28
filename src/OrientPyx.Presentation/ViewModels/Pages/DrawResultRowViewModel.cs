using System.Collections.ObjectModel;
using System.Globalization;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// One row of the draw result table: a competitor with the start time they were drawn. Shown after the
/// draw runs and saved back to the database on "Зберегти". Ordered by start time within the table.
/// </summary>
public sealed class DrawResultRowViewModel
{
    public DrawResultRowViewModel(
        Guid linkId,
        string groupName,
        string number,
        string fullName,
        string separationValue,
        TimeSpan startTime,
        string startTimeLabel,
        string historyLabel = "",
        string ratingLabel = "",
        string totalLabel = "",
        TimeSpan? handicapGap = null)
    {
        HistoryLabel = historyLabel;
        RatingLabel = ratingLabel;
        TotalLabel = totalLabel;
        HandicapGap = handicapGap;
        LinkId = linkId;
        GroupName = groupName;
        Number = number;
        FullName = fullName;
        SeparationValue = separationValue;
        StartTime = startTime;
        StartTimeLabel = startTimeLabel;
    }

    /// <summary>The «Рейтинг» column is shown (the last run was seeded); the label is blank for an unrated runner.</summary>
    public bool ShowRating { get; init; }

    /// <summary>The seeding rating (place / sum / points / field value); blank without one.</summary>
    public string RatingLabel { get; }

    /// <summary>The handicap total over the chosen days; blank without one.</summary>
    public string TotalLabel { get; }

    /// <summary>The handicap lag (full precision) written with the start; null for a plain draw.</summary>
    public TimeSpan? HandicapGap { get; }

    /// <summary>"+3:20"; blank without a handicap.</summary>
    public string GapLabel => HandicapGap is { } g ? "+" + ShownTime.Span(g) : string.Empty;

    /// <summary>The participant-day link the drawn start time is written to.</summary>
    public Guid LinkId { get; }

    public string GroupName { get; }
    public string Number { get; }
    public string FullName { get; }

    /// <summary>The value of the field the draw separated on (region/club/team), for the user to eyeball.</summary>
    public string SeparationValue { get; }

    public TimeSpan StartTime { get; }
    public string StartTimeLabel { get; }

    /// <summary>The competitor's start positions on the previous days, «1/5 · 4/5» (1-based position / group
    /// size, oldest day first); blank when there is no history.</summary>
    public string HistoryLabel { get; }

    /// <summary>Puts start times changed by hand («Аналіз старту») into the rows shown, keeping them in start order.</summary>
    public static void Apply(ObservableCollection<DrawResultRowViewModel> rows, IReadOnlyList<DrawStartAssignment> changed)
    {
        var starts = changed.ToDictionary(a => a.LinkId, a => a.StartTime);
        if (!rows.Any(r => starts.ContainsKey(r.LinkId)))
            return;
        var updated = rows
            .Select(r => starts.TryGetValue(r.LinkId, out var start) ? r.StartingAt(start) : r)
            .OrderBy(r => r.StartTime).ThenBy(r => r.GroupName)
            .ToList();
        rows.Clear();
        foreach (var row in updated)
            rows.Add(row);
    }

    private DrawResultRowViewModel StartingAt(TimeSpan start) => new(
        LinkId, GroupName, Number, FullName, SeparationValue, start, StartTimeFormat.Format(start),
        HistoryLabel, RatingLabel, TotalLabel, HandicapGap)
    {
        ShowRating = ShowRating,
    };

    /// <summary>Formats <see cref="DrawParticipant.History"/> for <see cref="HistoryLabel"/>.</summary>
    public static string FormatHistory(IReadOnlyList<DrawHistoryEntry> history)
        => string.Join(" · ", history.Select(h =>
            (h.Position + 1).ToString(CultureInfo.InvariantCulture) + "/" +
            h.GroupSize.ToString(CultureInfo.InvariantCulture)));
}
