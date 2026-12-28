using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;
using OrientPyx.Presentation.ViewModels;

namespace OrientPyx.Presentation.Views;

// A file dragged from the file manager onto the window: a competition archive is imported from any screen, any other file
// goes, while a competition is open, to the view model, which tells what it is by its content.
public partial class MainWindow
{
    // More than any list or course file; a video dropped by mistake is not read into memory.
    private const ulong MaxDropBytes = 50 * 1024 * 1024;

    private void AttachFileDrop()
    {
        DragDrop.SetAllowDrop(this, true);
        // Handled too: a control with a drag of its own (a column header of a preview) refuses files, the window takes them.
        AddHandler(DragDrop.DragEnterEvent, OnFileDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, OnFileDragLeave, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnFileDrop, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File))
        {
            // An in-app drag (a column, a group) outside its own drop zones: the window itself takes none.
            if (ReferenceEquals(e.Source, this))
                e.DragEffects = DragDropEffects.None;
            return;
        }

        var file = AcceptedFile(e);
        e.DragEffects = file is null ? DragDropEffects.None : DragDropEffects.Copy;
        ShowDropHint(file);
    }

    private void OnFileDragLeave(object? sender, DragEventArgs e) => ShowDropHint(null);

    private void OnFileDrop(object? sender, DragEventArgs e)
    {
        ShowDropHint(null);
        if (!e.DataTransfer.Contains(DataFormat.File))
            return;

        var file = AcceptedFile(e);
        e.DragEffects = file is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
        // After the handler: the file manager waits for the drop to end, and the import opens dialogs.
        if (file is not null)
            Dispatcher.UIThread.Post(() => ImportDroppedAsync(file).Forget());
    }

    private async Task ImportDroppedAsync(IStorageFile file)
    {
        if (DataContext is not MainWindowViewModel vm || !CanTakeDrop(vm))
            return;
        // The file manager is still in front, and the import asks questions.
        Activate();
        // A drop moves no focus, so a cell being typed in is saved here, as a click on the import button would do.
        UndoGesture.CommitLiveSession(includeText: true);

        if (IsArchive(file))
        {
            if (file.TryGetLocalPath() is { } path)
                await vm.ImportCompetitionFileAsync(path);
        }
        else
        {
            await vm.ImportDroppedFileAsync(file.Name, await ReadAsync(file));
        }
    }

    // The file's bytes; null when it can't be read (no access, removed, far too big).
    private static async Task<byte[]?> ReadAsync(IStorageFile file)
    {
        try
        {
            if ((await file.GetBasicPropertiesAsync()).Size > MaxDropBytes)
                return null;
            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            return memory.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The one dragged file, when this screen imports it now; several files at once are refused.
    private IStorageFile? AcceptedFile(DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !CanTakeDrop(vm))
            return null;
        if (e.DataTransfer.TryGetFiles() is not { } items || items.Take(2).ToList() is not [IStorageFile file])
            return null;
        return IsArchive(file) || vm.CanImportFiles ? file : null;
    }

    private static bool CanTakeDrop(MainWindowViewModel vm) =>
        !vm.Dialogs.IsOpen && !vm.Busy.IsBusy && !vm.IsSettingsOpen && !vm.IsNetworkOpen && !vm.IsAboutOpen;

    private static bool IsArchive(IStorageFile file) =>
        file.Name.EndsWith($".{EventArchiveConstants.Extension}", StringComparison.OrdinalIgnoreCase);

    private void ShowDropHint(IStorageFile? file)
    {
        if (file is not null && DataContext is MainWindowViewModel vm)
            FileDropText.Text = string.Format(vm.Localization.Get("Import.Drop.Hint"), file.Name);
        FileDropOverlay.IsVisible = file is not null;
    }
}
