using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Views.Pages;

public partial class TeamStandingsView : UserControl
{
    private ProtocolPreviewTable? _previewTable;
    private SummaryPreviewTable? _listTable;
    private TeamStandingsViewModel? _vm;

    public TeamStandingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(IsAttached ? DataContext as TeamStandingsViewModel : null);
    }

    private bool IsAttached => VisualRoot is not null;

    // The VM is a singleton that outlives this view: it is listened to only while the view is on screen.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach(DataContext as TeamStandingsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Attach(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Attach(TeamStandingsViewModel? vm)
    {
        if (_vm is not null)
            _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = vm;
        if (_vm is not null)
            _vm.PropertyChanged += OnVmPropertyChanged;

        _previewTable ??= this.FindControl<Grid>("PreviewTableHost") is { } host ? new ProtocolPreviewTable(host) : null;
        _previewTable?.Bind(vm);
        // The list's columns follow the standing's days: no drag-reorder (no host VM).
        _listTable ??= this.FindControl<Grid>("ListTableHost") is { } listHost ? new SummaryPreviewTable(listHost) : null;
        _listTable?.Render(vm?.ListPreview, vm?.ListPreviewNote ?? string.Empty);
    }

    // Each build hands over a new preview: re-bind the table to it (one rebuild per document).
    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TeamStandingsViewModel.Preview))
            _previewTable?.Bind(_vm);
        else if (e.PropertyName == nameof(TeamStandingsViewModel.ListPreview))
            _listTable?.Render(_vm?.ListPreview, _vm?.ListPreviewNote ?? string.Empty);
    }

    // «Заповнити за регламентом ▾»: the item's Tag names the template; the flyout closes first.
    private void OnTemplateClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string template } button || DataContext is not TeamStandingsViewModel vm)
            return;
        // A Button inside a Button.Flyout does not dismiss it: close the Popup hosting it (as «Учасники» do).
        if (TopLevel.GetTopLevel(button) is Avalonia.Controls.Primitives.PopupRoot { Parent: Avalonia.Controls.Primitives.Popup popup })
            popup.IsOpen = false;
        vm.ApplyTemplateCommand.Execute(template);
    }

    // Export the document to a .docx: the VM builds the bytes, the save dialog runs here (it needs the window's
    // StorageProvider), as on the protocol pages.
    private async void OnExportWordClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TeamStandingsViewModel vm || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;

        var result = await vm.GenerateWordAsync();
        if (result is null)
            return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = vm.ExportWordLabel,
            SuggestedFileName = result.SuggestedFileName,
            DefaultExtension = "docx",
            FileTypeChoices =
            [
                new FilePickerFileType("Word")
                {
                    Patterns = ["*.docx"],
                    MimeTypes = ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"]
                }
            ]
        });
        if (file is null)
            return;

        // A target open in Word is written beside it as "name (2).docx"; null means nothing was saved.
        if (await vm.FileSaver.SaveAsync(file, result.Bytes) is { } saved)
            ProtocolFileLauncher.TryOpen(saved);
    }
}
