using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// Default <see cref="IDialogService"/>. Holds the active dialog view model and raises change
/// notifications so the window's overlay shows/hides it. Shows one dialog at a time.
/// </summary>
public sealed partial class DialogService : ObservableObject, IDialogService
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private object? _current;

    public bool IsOpen => Current is not null;

    // The dialog an overlay covers (see KeepCurrent), until it closes itself.
    private object? _kept;

    public void KeepCurrent() => _kept = Current ?? _kept;

    partial void OnCurrentChanged(object? oldValue, object? newValue)
    {
        if (newValue is not null || _kept is null)
            return;
        var kept = _kept;
        if (ReferenceEquals(oldValue, kept))
            _kept = null;
        else
            Current = kept;
    }

    public async Task<ImportOptionsResult?> ShowImportOptionsAsync(ImportOptionsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            // Clear only if this dialog is still the one on screen (it always is here, but this
            // keeps the overlay correct if dialogs are ever nested in future).
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<bool> ConfirmAsync(ConfirmDialogViewModel dialog)
        => await ChooseAsync(dialog) == ConfirmDialogResult.Confirm;

    public async Task<ConfirmDialogResult> ChooseAsync(ConfirmDialogViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.ChoiceCompletion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<BulkAddChipsResult?> ShowBulkAddChipsAsync(BulkAddChipsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<AssignNumbersResult?> ShowAssignNumbersAsync(AssignNumbersViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<AssignChipsResult?> ShowAssignChipsAsync(AssignChipsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<ImportPreviewDecision?> ShowImportPreviewAsync(ImportPreviewViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<ChipScanResult?> ShowChipScanAsync(ChipScanViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<CopyParticipantsRequest?> ShowCopyParticipantsAsync(CopyParticipantsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<IReadOnlyList<DrawStartAssignment>?> ShowStartOrderAsync(StartOrderViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<IReadOnlyList<Guid>?> ShowGroupOrderAsync(GroupOrderViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<IReadOnlyList<QuickWithdrawalAssignment>?> ShowQuickWithdrawalAsync(QuickWithdrawalViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task ShowCustomFieldsAsync(CustomFieldsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<IofCourseData?> ShowSplitGroupsAsync(SplitGroupsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<TableValue?> ShowSettingTableAsync(SettingTableViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        // Nested over the settings dialog: one dialog shows at a time, so the caller's comes back afterwards.
        var previous = Current;
        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = previous;
        }
    }

    public async Task<int?> ShowChangeDayNumberAsync(ChangeDayNumberViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<string?> ShowFileLockedAsync(FileLockedViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<string?> ShowAddRegionAsync(AddRegionViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<string?> ShowAddClubAsync(AddClubViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<string?> ShowAddDusshAsync(AddDusshViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<CsvMappingResult?> ShowCsvMappingAsync(CsvMappingViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<BulkEditResult?> ShowBulkEditAsync(BulkEditViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<bool> ShowPrintSettingsAsync(PrintSettingsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task ShowStatementAsync(StatementViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<bool> ShowA4PrintSettingsAsync(A4PrintSettingsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        // The A4 settings modal may open on TOP of the statement modal. Save the current overlay and restore it
        // when this one closes, so the statement modal reappears instead of being cleared.
        var previous = Current;
        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = previous;
        }
    }

    public async Task<FinishReadoutEdit?> ShowFinishReadoutEditAsync(FinishReadoutEditViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<ActionScope?> ShowActionScopeAsync(ActionScopeViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<ExportFormat?> ShowExportFormatAsync(ExportFormatViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<BusinessLogic.Models.TeamRankingChanges?> ShowTeamRankingPreviewAsync(TeamRankingPreviewViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<IReadOnlyList<Guid>?> ShowProblematicControlsAsync(ProblematicControlsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<BusinessLogic.Models.NeutralLeg>>?> ShowNeutralLegsAsync(
        NeutralLegsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<BusinessLogic.Models.ClockOffsets?> ShowClockOffsetsAsync(ClockOffsetsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task ShowCoursePatternHelpAsync(CoursePatternHelpViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task ShowCoursePatternCheckAsync(CoursePatternCheckViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task ShowCoursePatternVariantsAsync(CoursePatternVariantsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task ShowScreenHelpAsync(ScreenHelpViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        // A dialog's own «?» (the CSV mapping) opens it over that dialog, which comes back when the help closes.
        var previous = Current;
        Current = dialog;
        try
        {
            await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = previous;
        }
    }

    public async Task ShowFinishAlertsAsync(FinishAlertsViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task ShowAppUpdatedAsync(AppUpdatedViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<UpdateAvailableChoice> ShowUpdateAvailableAsync(UpdateAvailableViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        // The toast that opens it floats above modals, so another dialog may be on screen: it comes back afterwards.
        var previous = Current;
        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = previous;
        }
    }

    public async Task ShowDrawClashHelpAsync(DrawClashHelpViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<ImportEventDecision?> ShowImportEventAsync(ImportEventViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<IReadOnlyDictionary<int, Guid>?> ShowImportDuplicatesAsync(ImportDuplicatesViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }

    public async Task<string?> ShowRenameEventAsync(RenameEventViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        Current = dialog;
        try
        {
            return await dialog.Completion;
        }
        finally
        {
            if (ReferenceEquals(Current, dialog))
                Current = null;
        }
    }
}
