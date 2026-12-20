using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Views.Pages;

public partial class BackupsView : UserControl
{
    private BackupsViewModel? _vm;

    public BackupsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => OnDataContextChanged();
        DetachedFromVisualTree += (_, _) => Unsubscribe();
    }

    // «Огляд…» beside the folder.
    private async void OnPickFolderClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _vm.Localization.Get("Backups.Folder.PickerTitle"),
            AllowMultiple = false,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            _vm.Folder = path; // never switches the copies on
    }

    private void OnDataContextChanged()
    {
        Unsubscribe();
        _vm = DataContext as BackupsViewModel;
        if (_vm is null)
            return;
        _vm.Localization.PropertyChanged += OnLocalizationChanged;
        BuildBands();
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => BuildBands();

    // The list: time, kind, size and the row's actions. Headers are baked into the bands, so a language switch rebuilds.
    private void BuildBands()
    {
        if (_vm is null)
            return;
        Sheet.Bands = new SheetColumnBuilder(_vm.Localization)
            .Text("Backups.Col.Time", nameof(BackupRowViewModel.TimeText), sortPath: nameof(BackupRowViewModel.Time), width: 170)
            .Text("Backups.Col.Kind", nameof(BackupRowViewModel.KindText), width: 190)
            .Text("Backups.Col.Size", nameof(BackupRowViewModel.SizeText), sortPath: nameof(BackupRowViewModel.Bytes), width: 110)
            .Custom("Backups.Col.Actions", BuildActionsCell, width: 300)
            .Bands;
    }

    private Control BuildActionsCell()
    {
        var restore = new Button
        {
            Classes = { "ghost", "small" },
            Content = _vm!.Localization.Get("Backups.Restore"),
            [ToolTip.TipProperty] = _vm.Localization.Get("Backups.Restore.Hint"),
        };
        restore.Click += (_, _) =>
        {
            if (restore.DataContext is BackupRowViewModel row)
                _vm.RestoreCommand.Execute(row);
        };
        var reveal = new Button
        {
            Classes = { "ghost", "small" },
            Content = _vm.Localization.Get("Backups.Reveal"),
        };
        reveal.Click += (_, _) =>
        {
            if (reveal.DataContext is BackupRowViewModel row)
                _vm.RevealCommand.Execute(row);
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Avalonia.Thickness(10, 0),
            Children = { restore, reveal },
        };
    }

    private void Unsubscribe()
    {
        if (_vm is not null)
            _vm.Localization.PropertyChanged -= OnLocalizationChanged;
        _vm = null;
    }
}
