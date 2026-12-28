using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;

namespace OrientPyx.Presentation.Views;

public partial class EventSelectionView : UserControl
{
    private EventSelectionViewModel? _vm;

    public EventSelectionView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => Unsubscribe();
        // Keyboard Delete on the selected row. Ctrl never skips the question here: a whole competition is at stake.
        Sheet.DeleteRequested += (_, e) => Delete(e.Row);
    }

    private void Delete(object row)
    {
        if (_vm is { CanDelete: true } vm && row is EventSummaryRowViewModel competition
            && vm.DeleteCommand.CanExecute(competition))
        {
            vm.DeleteCommand.Execute(competition);
        }
    }

    // Double-clicking a row opens that competition.
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is EventSelectionViewModel vm && vm.OpenCommand.CanExecute(null))
            vm.OpenCommand.Execute(null);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        Unsubscribe();
        _vm = DataContext as EventSelectionViewModel;
        if (_vm is null)
            return;

        _vm.Localization.PropertyChanged += OnLocalizationChanged;
        _vm.PropertyChanged += OnVmPropertyChanged;
        BuildBands();
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => BuildBands();

    // Becoming a station (or leaving that role) shows or hides the delete bin. The VM re-raises CanDelete on every
    // language switch too, which OnLocalizationChanged already rebuilds for — only a real change counts here.
    private bool? _builtWithDelete;

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EventSelectionViewModel.CanDelete) && _vm?.CanDelete != _builtWithDelete)
            BuildBands();
    }

    // Builds the table's columns. Headers are baked into the band model, so a language switch is
    // handled by rebuilding. Together they fit the window's default size without scrolling sideways.
    private void BuildBands()
    {
        if (_vm is null)
            return;

        var builder = new SheetColumnBuilder(_vm.Localization)
            .Text("EventSelection.Col.Identifier", nameof(EventSummaryRowViewModel.Identifier), width: 150)
            .Text("EventSelection.Col.Name", nameof(EventSummaryRowViewModel.Name), width: 260)
            .Text("EventSelection.Col.Venue", nameof(EventSummaryRowViewModel.Venue), width: 135,
                  toolTipPath: nameof(EventSummaryRowViewModel.Venue))
            // Sorted by the first day; the filter, the search and a copy take the text on screen.
            .Text("EventSelection.Col.Dates", nameof(EventSummaryRowViewModel.ShortDateRange), width: 130,
                  sortPath: nameof(EventSummaryRowViewModel.StartDate),
                  toolTipPath: nameof(EventSummaryRowViewModel.DateRange));
        builder.Bands[^1].Columns[^1].FilterPath = nameof(EventSummaryRowViewModel.ShortDateRange);
        _builtWithDelete = _vm.CanDelete;
        builder
            .Text("EventSelection.Col.Days", nameof(EventSummaryRowViewModel.DayCount), width: 65)
            .Custom("EventSelection.Col.Actions", BuildActionsCell, width: RowButtons.ColumnWidth(2));
        Sheet.Bands = builder.Bands;
    }

    // The row's small icon buttons: hide / show the competition and the delete bin (not on a station: the host's
    // competitions are deleted on the host).
    private Control BuildActionsCell()
    {
        var loc = _vm!.Localization;
        var hide = RowButtons.Icon(null);
        hide.Command = _vm.ToggleHiddenCommand;
        hide.Bind(Button.CommandParameterProperty, new Binding());
        ((Icon)hide.Content!).Bind(Icon.KindProperty, new Binding(nameof(EventSummaryRowViewModel.IsHidden))
        {
            Converter = new FuncValueConverter<bool, string>(hidden => hidden ? "Eye" : "EyeOff")
        });
        hide.Bind(ToolTip.TipProperty, new Binding(nameof(EventSummaryRowViewModel.IsHidden))
        {
            Converter = new FuncValueConverter<bool, string>(hidden =>
                loc.Get(hidden ? "EventSelection.Show" : "EventSelection.Hide"))
        });
        if (!_vm.CanDelete)
            return RowButtons.Cell(hide);

        var delete = RowButtons.Icon("Trash", loc.Get("EventSelection.Delete"), danger: true);
        delete.Click += (_, _) =>
        {
            if (delete.DataContext is { } row)
                Delete(row);
        };
        return RowButtons.Cell(hide, delete);
    }

    private void Unsubscribe()
    {
        if (_vm is not null)
        {
            _vm.Localization.PropertyChanged -= OnLocalizationChanged;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        _vm = null;
    }
}
