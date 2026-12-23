using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Views.Pages;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    // «Огляд…» beside the competitions folder; saved by «Зберегти шляхи».
    private async void OnPickEventsFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = vm.Localization.Get("EventsFolder.Title"),
            AllowMultiple = false,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            vm.EventsPath = path;
    }

    // «Скопіювати налаштування для…»: the chosen client's config piece (URL + token) to the clipboard.
    private void OnCopyMcpConfigClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        _ = clipboard.SetTextAsync(vm.Mcp.ClientConfig());
        vm.Mcp.Copied();
    }

    private void OnCopyMcpTokenClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || string.IsNullOrEmpty(vm.Mcp.Token) || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        _ = clipboard.SetTextAsync(vm.Mcp.Token);
        vm.Mcp.Copied();
    }
}
