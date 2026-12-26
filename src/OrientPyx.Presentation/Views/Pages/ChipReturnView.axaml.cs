using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Views.Pages;

public partial class ChipReturnView : UserControl
{
    private ChipReturnViewModel? _vm;

    public ChipReturnView()
    {
        InitializeComponent();
        Sheet.RowActionLabel = rows => _vm?.RowActionLabel(rows);
        Sheet.RowActionRequested += (_, rows) => _vm?.ToggleReturnedAsync(rows).Forget();
        DataContextChanged += (_, _) => Subscribe();
        DetachedFromVisualTree += (_, _) => Unsubscribe();
    }

    private void Subscribe()
    {
        Unsubscribe();
        _vm = DataContext as ChipReturnViewModel;
        if (_vm is null)
            return;
        _vm.Localization.PropertyChanged += OnLocalizationChanged;
        _vm.PropertyChanged += OnVmPropertyChanged;
        BuildBands();
    }

    private void Unsubscribe()
    {
        if (_vm is null)
            return;
        _vm.Localization.PropertyChanged -= OnLocalizationChanged;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = null;
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => BuildBands();

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChipReturnViewModel.DayNumbers) or nameof(ChipReturnViewModel.ShowCardColumn)
            or nameof(ChipReturnViewModel.IsMissingTab))
            BuildBands();
    }

    // Read-only columns: the chip, who had it on each day and — except among the missing — when it came back.
    private void BuildBands()
    {
        if (_vm is null)
            return;

        var builder = new SheetColumnBuilder(_vm.Localization)
            .Text("Chips.Col.Number", nameof(ChipReturnRowViewModel.Number), width: 120)
            .Text("Chips.Col.Note", nameof(ChipReturnRowViewModel.Note), width: 110);
        if (_vm.ShowCardColumn)
            builder.Text("Chips.Col.CardModel", nameof(ChipReturnRowViewModel.CardModel), width: 110);

        var days = _vm.DayNumbers;
        for (var i = 0; i < days.Count; i++)
        {
            builder.Text("ChipReturn.Col.Holder", $"{nameof(ChipReturnRowViewModel.DayHolders)}[{i}]", width: 300);
            if (days.Count > 1)
                builder.HeaderText(string.Format(_vm.Localization.Get("ChipReturn.Col.HolderDay"), days[i]));
        }

        if (!_vm.IsMissingTab)
            builder.Text("ChipReturn.Col.ReturnedAt", nameof(ChipReturnRowViewModel.ReturnedText), width: 130);
        Sheet.Bands = builder.Bands;
    }

    private void OnManualKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _vm is null)
            return;
        e.Handled = true;
        _vm.SubmitManualCommand.Execute(null);
    }

    private async void OnPickFileClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _vm.Localization.Get("Chips.Import.PickerTitle"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("CSV") { Patterns = ["*.csv"], MimeTypes = ["text/csv"] }]
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path && _vm is not null)
            _vm.FilePath = path;
    }
}
