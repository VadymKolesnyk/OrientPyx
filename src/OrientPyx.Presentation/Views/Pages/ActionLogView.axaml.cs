using System;
using System.ComponentModel;
using Avalonia.Controls;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Views.Pages;

public partial class ActionLogView : UserControl
{
    private ActionLogViewModel? _vm;

    public ActionLogView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => Unsubscribe();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        Unsubscribe();
        _vm = DataContext as ActionLogViewModel;
        if (_vm is null)
            return;
        _vm.Localization.PropertyChanged += OnLocalizationChanged;
        BuildBands();
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => BuildBands();

    private void BuildBands()
    {
        if (_vm is null)
            return;

        Sheet.Bands = new SheetColumnBuilder(_vm.Localization)
            .Text("ActionLog.Col.Time", nameof(ActionLogRowViewModel.Time), width: 130,
                  sortPath: nameof(ActionLogRowViewModel.TimeSort))
            .Text("ActionLog.Col.Origin", nameof(ActionLogRowViewModel.Origin), minWidth: 110)
            .Text("ActionLog.Col.Kind", nameof(ActionLogRowViewModel.Kind), minWidth: 90)
            .Text("ActionLog.Col.Table", nameof(ActionLogRowViewModel.Table), minWidth: 130)
            .Text("ActionLog.Col.Day", nameof(ActionLogRowViewModel.Day), width: 80)
            .Text("ActionLog.Col.Subject", nameof(ActionLogRowViewModel.Subject), minWidth: 180)
            // The text may be long: a fixed width, every field on its own line on hover.
            .Text("ActionLog.Col.Details", nameof(ActionLogRowViewModel.Details), width: 620,
                  toolTipPath: nameof(ActionLogRowViewModel.DetailsTip))
            .Bands;
    }

    private void Unsubscribe()
    {
        if (_vm is not null)
            _vm.Localization.PropertyChanged -= OnLocalizationChanged;
        _vm = null;
    }
}
