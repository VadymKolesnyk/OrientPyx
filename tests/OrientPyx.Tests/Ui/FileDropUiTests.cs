using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// A file dropped onto the window is recognized by its content and imported on its page from any screen; an unrecognized one
/// asks or explains; several at once and a drop over a dialog are refused; an archive is taken without a competition too.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class FileDropUiTests : IDisposable
{
    private const string ClassListXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ClassList xmlns="http://www.orienteering.org/datastandard/3.0" iofVersion="3.0">
          <Class><Name>Ч21</Name></Class>
          <Class><Name>Ж21</Name></Class>
        </ClassList>
        """;

    private const string OrganisationListXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <OrganisationList xmlns="http://www.orienteering.org/datastandard/3.0" iofVersion="3.0">
          <Organisation type="Club"><Name>Азимут</Name></Organisation>
        </OrganisationList>
        """;

    private readonly HeadlessApp _app;
    private readonly string _dir = Directory.CreateTempSubdirectory("orientpyx-drop").FullName;

    public FileDropUiTests(HeadlessApp app) => _app = app;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Fact]
    public async Task DroppedFileOpensItsPageAndIsImportedThere()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_drop"));
        var classes = await FileAsync("classes.xml", ClassListXml);
        var organisations = await FileAsync("clubs.dat", OrganisationListXml); // the content counts, not the name
        var csv = await FileAsync("entries.csv", "Коваль Олег;1990;Ч21;8002000\nБондар Ірина;1995;Ж21;8002001\n");

        // On the competition picker only an archive is taken (this one is broken: the program says so).
        await ShowPickerAsync();
        Assert.False(await DropAsync(classes));
        Assert.IsType<ImportOptionsViewModel>(await DropOpensDialogAsync(await FileAsync("cup.opyx", "x")));

        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.OnUiAsync(() => _app.Vm.OpenDashboardCommand.Execute(null));
        await _app.SettleAsync();

        // The hint while dragging; several files at once are refused.
        await DragAsync(RawDragEventType.DragEnter, classes);
        Assert.True(await HintShownAsync());
        await _app.ScreenshotAsync("file-drop-hint");
        await DragAsync(RawDragEventType.DragLeave, classes);
        Assert.False(await HintShownAsync());
        Assert.False(await DropAsync(classes, organisations));
        await _app.SettleAsync();
        Assert.Null(_app.Vm.Dialogs.Current);

        // From the dashboard: the class list opens «Групи» and imports there.
        Assert.True(await DropAsync(classes));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ConfirmDialogViewModel, what: "class list preview");
        Assert.False(await HintShownAsync());
        var groups = Assert.IsType<GroupsViewModel>(Shell().SelectedPage);

        // A dialog is open: nothing is taken, not even an archive.
        Assert.False(await DropAsync(classes));
        Assert.False(await DropAsync(await FileAsync("cup.opyx", "x")));
        await _app.OnUiAsync(() => ((ConfirmDialogViewModel)_app.Vm.Dialogs.Current!).ConfirmCommand.Execute(null));
        await _app.WaitUntilAsync(() => !_app.Vm.Dialogs.IsOpen && groups.Groups.Count == 2, what: "groups imported");

        await DropOpensDialogAsync(organisations);
        Assert.IsType<ClubsViewModel>(Shell().SelectedPage);
        Assert.IsType<CsvMappingViewModel>(await DropOpensDialogAsync(csv));
        Assert.IsType<ParticipantsViewModel>(Shell().SelectedPage);

        // A page that takes the file itself stays: courses on «КП», organisations on «Регіони».
        await _app.OnUiAsync(() => _app.Vm.OpenControlPointsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        await DropOpensDialogAsync(await FileAsync("courses.xml", "<CourseData/>"));
        Assert.IsType<ControlPointsViewModel>(Shell().SelectedPage);
        await _app.OnUiAsync(() => _app.Vm.OpenRegionsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        await DropOpensDialogAsync(organisations);
        Assert.IsType<RegionsViewModel>(Shell().SelectedPage);
        AssertNoUiErrors();
    }

    [Fact]
    public async Task UnrecognizedFileAsksOrExplains()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_drop_ask"));
        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.OnUiAsync(() => _app.Vm.OpenDashboardCommand.Execute(null));
        await _app.SettleAsync();
        var dashboard = Shell().SelectedPage;

        var pdf = Assert.IsType<ConfirmDialogViewModel>(await DropOpensDialogAsync(await FileAsync("map.pdf", "%PDF-1.7\n\0"), "file-drop-unknown"));
        Assert.Equal("Import.Drop.Unknown", pdf.MessageKey);
        var html = Assert.IsType<ConfirmDialogViewModel>(await DropOpensDialogAsync(await FileAsync("page.xml", "<html/>")));
        Assert.Equal("Import.Drop.Unknown", html.MessageKey);
        var list = Assert.IsType<ConfirmDialogViewModel>(await DropOpensDialogAsync(await FileAsync("list.xml", "<CompetitorList/>")));
        Assert.Equal("Import.WrongPage.Unsupported", list.MessageKey);
        Assert.Same(dashboard, Shell().SelectedPage);

        // A table without names: the columns can be mapped by hand.
        Assert.True(await DropAsync(await FileAsync("table.csv", "a;b\n1;2\n3;4\n")));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ConfirmDialogViewModel { MessageKey: "Import.Drop.UnknownTable" }, what: "table question");
        await _app.OnUiAsync(() => ((ConfirmDialogViewModel)_app.Vm.Dialogs.Current!).ConfirmCommand.Execute(null));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is CsvMappingViewModel, what: "column mapping");
        await _app.OnUiAsync(() => ((CsvMappingViewModel)_app.Vm.Dialogs.Current!).CancelCommand.Execute(null));
        await _app.SettleAsync();

        // A read-out file: a choice of the pages that watch one.
        Assert.True(await DropAsync(await FileAsync("readout.csv", "No.;SIID;Start time;Finish time\n1;8002000;;\n")));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ConfirmDialogViewModel { MessageKey: "Import.Drop.Readout" }, what: "read-out question");
        await _app.ScreenshotAsync("file-drop-readout");
        await _app.OnUiAsync(() => ((ConfirmDialogViewModel)_app.Vm.Dialogs.Current!).AlternateCommand.Execute(null));
        await _app.WaitUntilAsync(() => Shell().SelectedPage is ChipsViewModel, what: "chips page");
        await _app.SettleAsync();
        AssertNoUiErrors();
    }

    [Theory]
    [InlineData("<UOFData/>", ImportFileKind.ParticipantsXml)]
    [InlineData("\n<EntryList/>", ImportFileKind.ParticipantsXml)]
    [InlineData("<CourseData/>", ImportFileKind.Courses)]
    [InlineData("<ClassList/>", ImportFileKind.Classes)]
    [InlineData("<OrganisationList/>", ImportFileKind.Organisations)]
    [InlineData("<EventList/>", ImportFileKind.UnsupportedXml)]
    [InlineData("<CourseData", ImportFileKind.Unknown)]
    [InlineData("Прізвище, ім'я;Група\nКоваль Олег;Ч21\n", ImportFileKind.ParticipantsTable)]
    [InlineData("1;Коваль Олег;Ч21\n2;Бондар Ірина;Ж21\n", ImportFileKind.ParticipantsTable)]
    [InlineData("a;b\n1;2\n", ImportFileKind.UnknownTable)]
    [InlineData("No.;SIID;Surname;First name\n1;8002000;Коваль;Олег\n", ImportFileKind.Readout)]
    [InlineData("просто текст", ImportFileKind.Unknown)]
    [InlineData("", ImportFileKind.Unknown)]
    [InlineData("PK\x03\x04 not a workbook", ImportFileKind.Unknown)]
    public void FileIsRecognizedByItsContent(string content, ImportFileKind kind) =>
        Assert.Equal(kind, Core.GetRequiredService<ImportFileRecognizer>().Recognize(Encoding.UTF8.GetBytes(content)));

    private async Task<object> DropOpensDialogAsync(IStorageFile file, string? shot = null)
    {
        Assert.True(await DropAsync(file), $"{file.Name} refused");
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is not null, what: $"dialog after {file.Name}");
        var dialog = _app.Vm.Dialogs.Current!;
        if (shot is not null)
            await _app.ScreenshotAsync(shot);
        var close = (System.Windows.Input.ICommand)dialog.GetType().GetProperty("CancelCommand")!.GetValue(dialog)!;
        await _app.OnUiAsync(() => close.Execute(null));
        await _app.WaitUntilAsync(() => !_app.Vm.Dialogs.IsOpen, what: "dialog closed");
        await _app.SettleAsync();
        return dialog;
    }

    // Enter + drop at the middle of the window; true when the window took the files.
    private async Task<bool> DropAsync(params IStorageFile[] files)
    {
        await DragAsync(RawDragEventType.DragEnter, files);
        var accepted = await HintShownAsync();
        await DragAsync(RawDragEventType.Drop, files);
        return accepted;
    }

    private Task DragAsync(RawDragEventType type, params IStorageFile[] files) => _app.OnUiAsync(() =>
    {
        var data = new DataTransfer();
        foreach (var file in files)
            data.Add(DataTransferItem.CreateFile(file));
        _app.Window.DragDrop(new Point(_app.Window.Width / 2, _app.Window.Height / 2), type, data, DragDropEffects.Copy);
    });

    private Task<bool> HintShownAsync() =>
        _app.OnUiAsync(() => _app.Window.FindControl<Border>("FileDropOverlay")!.IsVisible);

    private async Task<IStorageFile> FileAsync(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(false));
        var file = await await _app.OnUiAsync(() => _app.Window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)));
        return file ?? throw new InvalidOperationException("The headless storage gave no file.");
    }

    private async Task ShowPickerAsync()
    {
        await _app.SettleAsync();
        if (_app.Vm.IsEventSelected)
        {
            await _app.OnUiAsync(() => _app.Vm.ChangeEventCommand.ExecuteAsync(null));
            await _app.SettleAsync();
        }
        else if (_app.Vm.CurrentView is CreateEventViewModel create)
        {
            await _app.OnUiAsync(() => create.CancelCommand.Execute(null));
            await _app.SettleAsync();
        }
        await _app.WaitUntilAsync(() => _app.Vm.CurrentView is EventSelectionViewModel, what: "picker shown");
    }

    private async Task OpenCompetitionAsync(string identifier)
    {
        await ShowPickerAsync();
        var selection = (EventSelectionViewModel)_app.Vm.CurrentView;
        if (!selection.Events.Any(e => e.Identifier == identifier))
        {
            var items = await selection.FetchEventsAsync();
            await _app.OnUiAsync(() => selection.Populate(items));
        }
        await _app.WaitUntilAsync(() => selection.Events.Any(e => e.Identifier == identifier), what: $"{identifier} listed");
        await _app.OnUiAsync(async () =>
        {
            selection.SelectedEvent = selection.Events.Single(e => e.Identifier == identifier);
            await selection.OpenCommand.ExecuteAsync(null);
        });
        await _app.WaitUntilAsync(() => _app.Vm.IsEventSelected, what: $"{identifier} opened");
        await _app.SettleAsync();
    }

    private ShellViewModel Shell()
    {
        var field = typeof(MainWindowViewModel).GetField("_shell", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (ShellViewModel)field.GetValue(_app.Vm)!;
    }

    private void AssertNoUiErrors()
    {
        if (_app.UiErrors.Count == 0)
            return;
        var text = string.Join(Environment.NewLine, _app.UiErrors.Select(e => e.ToString()));
        _app.UiErrors.Clear();
        Assert.Fail("UI errors: " + text);
    }
}
