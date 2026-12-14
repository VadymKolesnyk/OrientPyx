using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>
/// «Змінити порядок груп»: a modal listing the day's groups in their current order; rows are dragged into a new order
/// (the same drag + insertion line as the start-order editor). Callers <c>await</c> <see cref="Completion"/> for the
/// group ids in the new order (null on cancel, or when the order did not change).
/// </summary>
public sealed partial class GroupOrderViewModel : ObservableObject
{
    private readonly TaskCompletionSource<IReadOnlyList<Guid>?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly IReadOnlyList<Guid> _original;

    public GroupOrderViewModel(ILocalizationService localization, IEnumerable<GroupOrderItem> groups)
    {
        Localization = localization;
        Items = new ObservableCollection<GroupOrderItemViewModel>(groups.Select(g => new GroupOrderItemViewModel(g)));
        _original = Items.Select(i => i.GroupId).ToList();
        Renumber();

        Localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Hint));
        };
    }

    public ILocalizationService Localization { get; }

    public string Title => Localization.Get("Groups.Order.Title");
    public string Hint => Localization.Get("Groups.Order.Hint");

    /// <summary>The day's groups in the current (draggable) order.</summary>
    public ObservableCollection<GroupOrderItemViewModel> Items { get; }

    /// <summary>Completes with the new order on save (null when cancelled or unchanged).</summary>
    public Task<IReadOnlyList<Guid>?> Completion => _completion.Task;

    // ── Drag state (mirrors StartOrderViewModel)

    private GroupOrderItemViewModel? _draggingItem;

    /// <summary>Marks a row as being dragged so the view fades it.</summary>
    public void BeginDrag(GroupOrderItemViewModel item)
    {
        _draggingItem = item;
        item.IsDragging = true;
    }

    /// <summary>Clears the drag state (fade off, any insertion line off).</summary>
    public void EndDrag()
    {
        if (_draggingItem is not null)
            _draggingItem.IsDragging = false;
        _draggingItem = null;
        ClearDropIndicator();
    }

    /// <summary>Shows the insertion line before the item at <paramref name="index"/> (at the end when it equals the
    /// count).</summary>
    public void SetDropIndicator(int index)
    {
        for (var i = 0; i < Items.Count; i++)
            Items[i].ShowDropLineBefore = i == index;
        ShowDropLineAtEnd = index >= Items.Count;
    }

    /// <summary>Hides every insertion line.</summary>
    public void ClearDropIndicator()
    {
        foreach (var item in Items)
            item.ShowDropLineBefore = false;
        ShowDropLineAtEnd = false;
    }

    /// <summary>True when a drop would land at the very end of the list.</summary>
    [ObservableProperty]
    private bool _showDropLineAtEnd;

    /// <summary>Moves the dragged group to <paramref name="targetIndex"/> (an insertion index, 0…count).</summary>
    public void MoveTo(GroupOrderItemViewModel dragged, int targetIndex)
    {
        var from = Items.IndexOf(dragged);
        if (from < 0)
            return;

        // Removing an earlier item shifts everything after it down by one.
        if (targetIndex > from)
            targetIndex--;
        targetIndex = Math.Clamp(targetIndex, 0, Items.Count - 1);
        if (targetIndex != from)
            Items.Move(from, targetIndex);
        Renumber();
    }

    /// <summary>«За назвою»: puts the groups in name order (natural: «М10» before «М12» before «М21»).</summary>
    [RelayCommand]
    private void SortByName()
    {
        var sorted = Items.OrderBy(i => i.Name, NaturalNameComparer.Instance).ToList();
        for (var i = 0; i < sorted.Count; i++)
        {
            var from = Items.IndexOf(sorted[i]);
            if (from != i)
                Items.Move(from, i);
        }
        Renumber();
    }

    private void Renumber()
    {
        for (var i = 0; i < Items.Count; i++)
            Items[i].Position = i + 1;
    }

    [RelayCommand]
    private void Confirm()
    {
        var order = Items.Select(i => i.GroupId).ToList();
        _completion.TrySetResult(order.SequenceEqual(_original) ? null : order);
    }

    [RelayCommand]
    private void Cancel() => _completion.TrySetResult(null);

    // Compares names with digit runs as numbers, so «Ж10» < «Ж12» < «Ж105».
    private sealed class NaturalNameComparer : IComparer<string>
    {
        public static readonly NaturalNameComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            x ??= string.Empty;
            y ??= string.Empty;
            int i = 0, j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
                {
                    var si = i;
                    var sj = j;
                    while (i < x.Length && char.IsDigit(x[i])) i++;
                    while (j < y.Length && char.IsDigit(y[j])) j++;
                    var a = x[si..i].TrimStart('0');
                    var b = y[sj..j].TrimStart('0');
                    var byNumber = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
                    if (byNumber != 0)
                        return byNumber;
                    continue;
                }

                var c = string.Compare(x[i].ToString(), y[j].ToString(), StringComparison.CurrentCultureIgnoreCase);
                if (c != 0)
                    return c;
                i++;
                j++;
            }
            return (x.Length - i).CompareTo(y.Length - j);
        }
    }
}

/// <summary>One group handed to the group-order dialog.</summary>
public sealed record GroupOrderItem(Guid GroupId, string Name, string Details);

/// <summary>One draggable row in the group-order dialog.</summary>
public sealed partial class GroupOrderItemViewModel : ObservableObject
{
    public GroupOrderItemViewModel(GroupOrderItem item)
    {
        GroupId = item.GroupId;
        Name = item.Name;
        Details = item.Details;
    }

    public Guid GroupId { get; }
    public string Name { get; }

    /// <summary>A short secondary line (discipline / distance), may be empty.</summary>
    public string Details { get; }

    /// <summary>1-based place in the current order.</summary>
    [ObservableProperty]
    private int _position;

    /// <summary>True while this row is the one being dragged (used to fade it).</summary>
    [ObservableProperty]
    private bool _isDragging;

    /// <summary>True when the insertion line should be drawn immediately above this row.</summary>
    [ObservableProperty]
    private bool _showDropLineBefore;
}
