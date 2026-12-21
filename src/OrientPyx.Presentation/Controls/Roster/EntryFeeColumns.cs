using System.Collections.Generic;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// Builds the shared entry-fee "tail" columns appended to the end of the participants table by both
/// <see cref="DayColumnBuilder"/> and <see cref="RosterColumnBuilder"/>: an optional raised-fee flag,
/// one checkbox column per discount (including the auto-applied FSOU-member discount), and a read-only
/// total. Kept in one place so the two builders stay in step.
/// </summary>
internal static class EntryFeeColumns
{
    /// <summary>
    /// Appends the entry-fee bands to <paramref name="bands"/> (just before the trailing actions band).
    /// The raised-fee flag is added only when <paramref name="raisedFeeEnabled"/> is true and the
    /// competition is NOT charging per day — in per-day mode the flag belongs to each day, so it is a
    /// per-day block instead of this one competition-level column. Discount
    /// columns are headed by the discount's own name; the FSOU-member discount's checkbox is disabled
    /// (it follows «Член ФСОУ» rather than being clicked). Columns key off the discount id so a hidden
    /// set survives rebuilds.
    /// </summary>
    public static void Append(
        List<SheetBand> bands,
        ILocalizationService loc,
        IReadOnlyList<EntryFeeDiscount> discounts,
        bool raisedFeeEnabled,
        bool paymentPerDay,
        bool singleDay = false)
    {
        if (raisedFeeEnabled && !paymentPerDay)
        {
            var raised = new SheetColumn(SheetCellKind.RaisedFeeFlag)
            {
                Header = loc.Get("Participants.Col.RaisedFee"),
                Width = 120,
                WidthCapped = true,
                Key = "fee:raised",
                PickerLabel = loc.Get("Participants.Col.RaisedFee"),
                // Both rows carry the flag as PaysRaisedFee (the cell binds it): paste, the fill handle and clearing a
                // selection write it like any other flag column.
                PastePath = nameof(ParticipantRosterRowViewModel.PaysRaisedFee),
                CheckPaste = true,
            };
            bands.Add(new SheetBand(SheetBand.BandKind.Identity, [raised]) { Header = raised.Header });
        }

        for (var i = 0; i < discounts.Count; i++)
        {
            var discount = discounts[i];
            // The FSOU-member discount is applied automatically off «Член ФСОУ»; its own column would
            // just be a permanently-disabled duplicate of that checkbox, so we don't show it.
            if (discount.IsFsouMemberDiscount)
            {
                continue;
            }

            var index = i;
            var label = string.IsNullOrWhiteSpace(discount.Name)
                ? loc.Get("EntryFees.Discount.Unnamed")
                : discount.Name;
            var col = new SheetColumn(SheetCellKind.Custom)
            {
                Header = label,
                Width = 120,
                WidthCapped = true,
                // Stable key by discount id, so hiding a discount column survives a rebuild / rename.
                Key = $"fee:discount:{discount.Id}",
                PickerLabel = label,
                // Copy reads the flag's bool (rendered as a "+"/"" mark) for off-screen rows; the cell
                // is a checkbox with no value path otherwise.
                CopyPath = $"DiscountFlags[{index}].{nameof(DiscountFlagViewModel.IsSelected)}",
                // Paste writes the flag(s) back to the same bool — except the auto-applied FSOU-member
                // discount, which follows «Член ФСОУ» and is never set by hand.
                PastePath = discount.IsFsouMemberDiscount ? null : $"DiscountFlags[{index}].{nameof(DiscountFlagViewModel.IsSelected)}",
                CheckPaste = !discount.IsFsouMemberDiscount,
                CellBuilder = () => RosterCellFactory.BuildDiscountFlag(index, enabled: !discount.IsFsouMemberDiscount),
            };
            bands.Add(new SheetBand(SheetBand.BandKind.Identity, [col]) { Header = label });
        }

        var total = new SheetColumn(SheetCellKind.TotalFee)
        {
            Header = loc.Get("Participants.Col.TotalFee"),
            Width = 130,
            WidthCapped = true,
            Key = "fee:total",
            PickerLabel = loc.Get("Participants.Col.TotalFee"),
            // Both row VMs expose a numeric TotalEntryFee used for sorting/filtering. The day grid shows
            // one day, so its column shows (and sorts/sums) only that day's share of the fee.
            SortPath = singleDay ? "DayEntryFee" : "TotalEntryFee",
            // The status bar sums this over the displayed (filtered) rows.
            SummaryPath = singleDay ? "DayEntryFee" : "TotalEntryFee",
            IdentityPath = singleDay ? "FormattedDayFee" : string.Empty,
            ToolTipPath = singleDay ? "DayFeeBreakdown" : string.Empty,
        };
        bands.Add(new SheetBand(SheetBand.BandKind.Identity, [total]) { Header = total.Header });
    }
}
