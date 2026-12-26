using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>One rental chip on «Здача чіпів»: read-only, who had it on each day and when it came back.</summary>
public sealed partial class ChipReturnRowViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Number), nameof(Note), nameof(CardModel), nameof(DayHolders), nameof(ReturnedText))]
    private ChipReturnItem _item;

    public ChipReturnRowViewModel(ChipReturnItem item) => _item = item;

    public Guid Id => Item.Id;
    public string Number => Item.Number;
    public string Note => Item.Note;

    public string CardModel => SiCard.Identify(Number) is { } card ? card.Model
        : string.IsNullOrWhiteSpace(Number) ? string.Empty : "—";

    /// <summary>Aligned with the page's day list; «—» on a day nobody had the chip.</summary>
    public IReadOnlyList<string> DayHolders => Item.Holders.Select(h => h.Length == 0 ? "—" : h).ToList();

    public string ReturnedText => TimeText(Item.ReturnedAt);

    /// <summary>Day first, so the column sorts by time within a competition.</summary>
    public static string TimeText(DateTimeOffset? at) =>
        at?.ToLocalTime().ToString("dd.MM HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty;
}
