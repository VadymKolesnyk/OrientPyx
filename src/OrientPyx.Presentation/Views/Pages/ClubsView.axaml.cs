using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.Views.Pages;

public partial class ClubsView : UserControl
{
    private ClubsViewModel? _vm;

    public ClubsView()
    {
        InitializeComponent();
        SheetEditing.Bind(this, Sheet);
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => Unsubscribe();
        AddHandler(PointerPressedEvent, OnTunnelPointerPressed, RoutingStrategies.Tunnel);
    }

    // «Імпорт з IOF XML»: pick an OrganisationList; the VM previews and adds the new clubs and regions.
    private async void OnImportIofClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var xml = await XmlFilePicker.ReadAsync(this, _vm.Localization.Get("IofLists.Organisations.Title"));
        if (xml is not null)
            await _vm.ImportOrganisationsAsync(xml);
    }

    private void OnDeleteRequested(object? sender, SheetDeleteEventArgs e)
    {
        if (_vm is null || e.Row is not ClubRowViewModel row)
            return;
        DeleteRow(row, e.SkipConfirm);
    }

    private bool _deleteCtrlDown;

    private void OnTunnelPointerPressed(object? sender, PointerPressedEventArgs e)
        => _deleteCtrlDown = PlatformKeys.IsCommandClick(e.KeyModifiers);

    private void OnDeleteButton(object row)
    {
        if (_vm is null || row is not ClubRowViewModel club)
            return;
        var skipConfirm = _deleteCtrlDown;
        _deleteCtrlDown = false;
        DeleteRow(club, skipConfirm);
    }

    private void DeleteRow(ClubRowViewModel row, bool skipConfirm)
    {
        if (skipConfirm)
            _ = _vm!.DeleteClubNoConfirmAsync(row);
        else
            _ = _vm!.DeleteClubCommand.ExecuteAsync(row);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        Unsubscribe();
        _vm = DataContext as ClubsViewModel;
        if (_vm is null)
            return;

        _vm.Localization.PropertyChanged += OnLocalizationChanged;
        _vm.FocusGridRequested += OnFocusGridRequested;
        BuildBands();
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => BuildBands();

    private void OnFocusGridRequested(object? sender, EventArgs e)
        => Avalonia.Threading.Dispatcher.UIThread.Post(() => Sheet.Focus());

    private void BuildBands()
    {
        if (_vm is null)
            return;

        Sheet.Bands = new SheetColumnBuilder(_vm.Localization)
            .Text("Clubs.Col.Name", nameof(ClubRowViewModel.Name),
                  editPath: nameof(ClubRowViewModel.Name), minWidth: 240)
            .Text("Clubs.Col.Count", nameof(ClubRowViewModel.ParticipantCount), minWidth: 160)
            .DeleteAction(OnDeleteButton, "Clubs.Delete")
            .Bands;
    }

    private void Unsubscribe()
    {
        if (_vm is not null)
        {
            _vm.Localization.PropertyChanged -= OnLocalizationChanged;
            _vm.FocusGridRequested -= OnFocusGridRequested;
        }
        _vm = null;
    }
}
