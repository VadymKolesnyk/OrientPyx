using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.Presentation.ViewModels;

/// <summary>
/// A single row in the competition selection table. Wraps an <see cref="EventSummary"/> so the shared
/// <c>SheetTable</c> can bind to it and the hidden flag can raise change notifications when toggled.
/// </summary>
public sealed partial class EventSummaryRowViewModel : ObservableObject
{
    public EventSummaryRowViewModel(EventSummary summary)
    {
        Summary = summary;
    }

    public EventSummary Summary { get; }

    public string Identifier => Summary.Identifier;
    public string Name => Summary.Name;
    public string Venue => Summary.Venue;
    public string DateRange => Summary.DateRange;
    public int DayCount => Summary.DayCount;
    public DateTimeOffset? StartDate => Summary.StartDate ?? Summary.EndDate;

    /// <summary>The dates as the table shows them, without what both ends share: «16–17.05.2026», «30.05–01.06.2026».</summary>
    public string ShortDateRange => Summary is { StartDate: { } start, EndDate: { } end } && start.Date != end.Date
        ? start.ToString(start.Year != end.Year ? "dd.MM.yyyy" : start.Month != end.Month ? "dd.MM" : "dd")
          + $"–{end:dd.MM.yyyy}"
        : DateRange;

    /// <summary>Mirrors <see cref="EventSummary.IsHidden"/>; raise it when the flag is toggled.</summary>
    public bool IsHidden => Summary.IsHidden;

    /// <summary>Call after <see cref="EventSummary.IsHidden"/> has changed to refresh the row.</summary>
    public void RaiseHiddenChanged() => OnPropertyChanged(nameof(IsHidden));
}
