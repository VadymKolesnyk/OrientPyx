using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// The participant tables' columns for the competition's additional fields (Р-13): one single-column identity band
/// per field, keyed <c>field.&lt;key&gt;</c> so a hidden/reordered column survives rebuilds and languages. Cells bind
/// the row's <c>Fields[key]</c> cell view model: text/number → an editable text cell, flag → a check box, choice →
/// a dropdown; a value outside the choice list / a non-number reads red (Р-18). Shared by the day grid and the
/// roster (both rows expose <c>Fields</c>).
/// </summary>
internal static class CustomFieldColumns
{
    public static void Append(List<SheetBand> bands, IReadOnlyList<CustomField>? fields, ILocalizationService loc)
    {
        foreach (var field in fields ?? [])
        {
            var band = Band(field, loc);
            // The system fields stand beside what they describe: «Стать» after the birth date, «№ команди» after the
            // region / club / ДЮСШ the team is counted by, «ФСТ» after it. (A saved view keeps its own order; a column it
            // does not know yet goes after its neighbour in this order — SheetTable.)
            var after = field.Key switch
            {
                CustomField.SexKey when field.IsSystem => "id:Participants.Col.BirthDate",
                CustomField.TeamNumberKey when field.IsSystem => "id:Participants.Col.Dussh",
                CustomField.SportsSocietyKey when field.IsSystem => CustomField.ColumnPrefix + CustomField.TeamNumberKey,
                _ => null
            };
            var index = after is null ? -1 : bands.FindIndex(b => b.Columns.Any(c => c.Key == after));
            if (index >= 0)
                bands.Insert(index + 1, band);
            else
                bands.Add(band);
        }
    }

    // The header of a field: a system field's is localized, a user / plugin field's is its own label.
    private static string HeaderOf(CustomField field, ILocalizationService loc) => SystemFieldLabels.LabelOf(field, loc);

    private static SheetBand Band(CustomField field, ILocalizationService loc)
    {
        {
            var cell = $"{nameof(ParticipantDayRowViewModel.Fields)}[{field.Key}]";
            var text = $"{cell}.{nameof(ParticipantFieldCellViewModel.Text)}";
            var isFlag = field.Kind == CustomFieldKind.Bool;
            var header = HeaderOf(field, loc);
            var column = new SheetColumn(SheetCellKind.Custom)
            {
                Header = header,
                PickerLabel = header,
                Key = CustomField.ColumnPrefix + field.Key,
                SortPath = isFlag ? $"{cell}.{nameof(ParticipantFieldCellViewModel.Checked)}" : text,
                // Paste writes the text (normalised on save: "ж" becomes the option «Ж», a value outside the list
                // stays and reads red, Р-18) or, for a flag, the bool. A choice cell is a dropdown with
                // no text editor, so even a single value is written straight to the row.
                PastePath = isFlag ? $"{cell}.{nameof(ParticipantFieldCellViewModel.Checked)}" : text,
                CheckPaste = isFlag,
                PasteWritesValue = field.Kind == CustomFieldKind.Choice,
                CellBuilder = () => BuildCell(field, cell, loc),
            };
            if (isFlag)
            {
                column.Width = 110;
                column.WidthCapped = true;
            }
            else if (field.IsSystem)
            {
                column.Width = field.Key switch
                {
                    CustomField.SexKey => 75,
                    CustomField.SportsSocietyKey => 70,
                    _ => 115,   // «№ команди»
                };
                column.WidthCapped = true;
            }
            if (field.IsSystem && field.Key == CustomField.SexKey)
            {
                // A man in a women's group tints the whole cell red (as an underpaid «Оплата» does), not the text,
                // and says why on hover.
                column.CellBackgroundPath = $"{cell}.{nameof(ParticipantFieldCellViewModel.ViolatesGroup)}";
                column.CellBackgroundBrush = Behaviors.RowHighlight.FlagBrush;
                column.CellBackgroundTooltipPath = $"{cell}.{nameof(ParticipantFieldCellViewModel.GroupViolationTooltip)}";
            }
            return new SheetBand(SheetBand.BandKind.Identity, [column]) { Header = column.Header };
        }
    }

    private static Control BuildCell(CustomField field, string cell, ILocalizationService loc)
    {
        var invalid = $"{cell}.{nameof(ParticipantFieldCellViewModel.IsInvalid)}";
        switch (field.Kind)
        {
            case CustomFieldKind.Bool:
            {
                var box = new CheckBox
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    [!ToggleButton.IsCheckedProperty] = new Binding($"{cell}.{nameof(ParticipantFieldCellViewModel.Checked)}")
                    {
                        Mode = BindingMode.TwoWay
                    }
                };
                SheetLock.DisableWhenLocked(box);
                return box;
            }
            case CustomFieldKind.Choice:
            {
                var selected = $"{cell}.{nameof(ParticipantFieldCellViewModel.Selected)}";
                return new LazyComboCell(
                    () =>
                    {
                        var combo = new SearchableComboBox
                        {
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Stretch,
                            SearchWatermark = loc.Get("Common.Search"),
                            ItemTemplate = new FuncDataTemplate<FieldChoiceOption>((_, _) =>
                                new TextBlock { [!TextBlock.TextProperty] = new Binding(nameof(FieldChoiceOption.Label)) })
                        };
                        combo[!ItemsControl.ItemsSourceProperty] =
                            new Binding($"{cell}.{nameof(ParticipantFieldCellViewModel.Options)}");
                        combo[!SelectingItemsControl.SelectedItemProperty] = new Binding(selected) { Mode = BindingMode.TwoWay };
                        return combo;
                    },
                    $"{selected}.{nameof(FieldChoiceOption.Label)}",
                    restingDangerPath: invalid,
                    selectedPath: null);
            }
            default:
            {
                var text = $"{cell}.{nameof(ParticipantFieldCellViewModel.Text)}";
                return new LazyTextCell(text, text, new SheetTextOptions
                {
                    // Commit on leaving the cell: the stored value is normalised (e.g. "1,5" → "1.5"), which
                    // must not rewrite the text mid-typing.
                    CommitOnLostFocus = true,
                    // No numeric mask on a number field: a non-number is kept and shown red (Р-19).
                    DangerPath = invalid,
                });
            }
        }
    }
}
