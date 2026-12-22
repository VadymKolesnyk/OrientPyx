using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Views.Pages;

public partial class TeamRankingsView : UserControl
{
    private TeamRankingsViewModel? _vm;
    private bool _deleteCtrlDown;

    public TeamRankingsView()
    {
        InitializeComponent();
        SheetEditing.Bind(this, Sheet, PointsSheet);
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => Unsubscribe();
        // Ctrl+Click on a row's delete button skips the confirmation (same approach as the other grids).
        AddHandler(PointerPressedEvent, (_, e) => _deleteCtrlDown = PlatformKeys.IsCommandClick(e.KeyModifiers), RoutingStrategies.Tunnel);
        Sheet.UndoRowLabel = row => (row as TeamRankingRowViewModel)?.StoredName;
        PointsSheet.UndoRowLabel = row => (row as TeamRankingPointsRowViewModel)?.Name;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        Unsubscribe();
        _vm = DataContext as TeamRankingsViewModel;
        if (_vm is null)
            return;
        _vm.Localization.PropertyChanged += OnLocalizationChanged;
        _vm.ColumnsChanged += OnColumnsChanged;
        _vm.FocusGridRequested += OnFocusGridRequested;
        BuildBands();
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => BuildBands();

    private void OnColumnsChanged(object? sender, EventArgs e) => BuildBands();

    private void OnFocusGridRequested(object? sender, EventArgs e)
        => Avalonia.Threading.Dispatcher.UIThread.Post(() => Sheet.Focus());

    private void BuildBands()
    {
        if (_vm is null)
            return;

        var builder = new SheetColumnBuilder(_vm.Localization)
            // Only an additional ranking has a name of its own; a group's row is named by the group.
            .Text("TeamRankings.Col.Name", nameof(TeamRankingRowViewModel.Name),
                  editPath: nameof(TeamRankingRowViewModel.Name), minWidth: 160,
                  enabledPath: nameof(TeamRankingRowViewModel.CanDelete), commitOnLostFocus: true);
        for (var i = 0; i < _vm.Groups.Count; i++)
        {
            var cell = $"{nameof(TeamRankingRowViewModel.Cells)}[{i}].";
            builder.Check("TeamRankings.Col.Group", cell + nameof(TeamRankingCellViewModel.IsOn),
                          width: Math.Clamp(48 + 9 * _vm.Groups[i].Name.Length, 84, 220),
                          enabledPath: cell + nameof(TeamRankingCellViewModel.CanEdit))
                   .HeaderText(_vm.Groups[i].Name)
                   .CellTint(cell + nameof(TeamRankingCellViewModel.IsRejected), Avalonia.Media.Brushes.MistyRose,
                             tooltipPath: cell + nameof(TeamRankingCellViewModel.Reason));
        }
        Sheet.Bands = builder
            .Text("TeamRankings.Col.Teams", nameof(TeamRankingRowViewModel.TeamCount), width: 90)
            .DeleteAction(OnDeleteButton, "TeamRankings.Delete")
            .Bands;

        PointsSheet.Bands = new SheetColumnBuilder(_vm.Localization)
            .Text("TeamRankings.Col.Group", nameof(TeamRankingPointsRowViewModel.Name), minWidth: 90)
            .Combo("TeamRankings.Col.Points", nameof(TeamRankingPointsRowViewModel.Options),
                   nameof(TeamRankingPointsRowViewModel.Selected), nameof(TeamRankingOption.Label), minWidth: 140)
            .Bands;
    }

    private void OnDeleteRequested(object? sender, SheetDeleteEventArgs e) =>
        _vm?.DeleteAsync(e.Row as TeamRankingRowViewModel, e.SkipConfirm).Forget();

    private void OnDeleteButton(object row)
    {
        var skipConfirm = _deleteCtrlDown;
        _deleteCtrlDown = false;
        _vm?.DeleteAsync(row as TeamRankingRowViewModel, skipConfirm).Forget();
    }

    private void OnLockedEditAttempted(object? sender, SheetLockedEditEventArgs e)
    {
        if (DataContext is PageViewModelBase vm)
            vm.ExplainDayLockAsync(e.DayNumber, e.Merged).Forget();
    }

    private void Unsubscribe()
    {
        if (_vm is not null)
        {
            _vm.Localization.PropertyChanged -= OnLocalizationChanged;
            _vm.ColumnsChanged -= OnColumnsChanged;
            _vm.FocusGridRequested -= OnFocusGridRequested;
        }
        _vm = null;
    }
}
