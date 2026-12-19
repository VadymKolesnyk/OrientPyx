using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Views.Pages;

public partial class AutoExportView : UserControl
{
    public AutoExportView()
    {
        InitializeComponent();
    }

    // «Огляд…» beside the folder.
    private async void OnPickFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AutoExportViewModel vm || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = vm.Localization.Get("AutoExport.Folder.PickerTitle"),
            AllowMultiple = false,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            vm.Folder = path;
    }

    // «Огляд…» beside the program run after a write.
    private async void OnPickProgramClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AutoExportViewModel vm || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = vm.Localization.Get("AutoExport.Command.PickerTitle"),
            AllowMultiple = false,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            vm.CommandPath = path;
    }

    // Copies the whole log.
    private void OnCopyLogClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AutoExportViewModel vm || string.IsNullOrEmpty(vm.LogText))
            return;
        TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(vm.LogText);
    }
}
