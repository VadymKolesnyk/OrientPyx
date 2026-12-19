using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Presentation.Views.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// «Імпорт з CSV/Excel» on the real window: a headerless file opens with the header switch off, the preview draws
/// 20 rows under every column, switching the header on re-labels the columns, the window's «?» opens its help over it
/// and the mapping window comes back, and an import without a header brings in the first row too.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class CsvMappingUiTests
{
    private readonly HeadlessApp _app;

    public CsvMappingUiTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    private static readonly string[] Names =
        ["Коваль Олег", "Бондар Ірина", "Шевченко Андрій", "Мельник Софія", "Ткаченко Максим", "Кравченко Анна", "Олійник Денис"];

    // 30 participants, no header row: ПІБ;рік;група;чіп.
    private static string HeaderlessCsv() => string.Join("\n", Enumerable.Range(0, 30).Select(i =>
        $"{Names[i % Names.Length]} {(char)('А' + i)}{(char)('а' + i % 20)};{1980 + i * 7 % 23};{(i % 2 == 0 ? "Ч21" : "Ж21")};{8002000 + i}")) + "\n";

    [Fact]
    public async Task PreviewHeaderSwitchHelpAndHeaderlessImport()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_csvmap"));
        await c.AddGroupAsync("Ч21", "31");
        await c.AddGroupAsync("Ж21", "31");
        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var participants = Assert.IsType<ParticipantsViewModel>(Shell().SelectedPage);

        var import = _app.OnUiAsync(() => participants.ImportFromCsvAsync(HeaderlessCsv()));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is CsvMappingViewModel, what: "CSV mapping open");
        var vm = (CsvMappingViewModel)_app.Vm.Dialogs.Current!;
        await _app.SettleAsync();

        Assert.False(vm.HasHeader);
        Assert.Equal(30, vm.RowCount);
        var view = await _app.OnUiAsync(() => _app.Window.GetVisualDescendants().OfType<CsvMappingView>().Single());
        // Four columns of 20 cells each, plus the row numbers.
        Assert.Equal(5 * CsvMappingViewModel.PreviewRowCount, await _app.OnUiAsync(() => PreviewCells(view)));
        var firstCaption = await _app.OnUiAsync(() => ColumnCaptions(view).First());
        Assert.Equal(vm.Columns[1].Label, firstCaption);
        await _app.ScreenshotAsync("csv-mapping-headerless");

        // The header switch: the first row names the columns now.
        await _app.OnUiAsync(() => vm.HasHeader = true);
        await _app.SettleAsync();
        Assert.Equal(Names[0] + " Аа", await _app.OnUiAsync(() => ColumnCaptions(view).First()));
        Assert.Equal(29, vm.RowCount);
        await _app.OnUiAsync(() => vm.HasHeader = false);
        await _app.SettleAsync();

        // «?» shows the window's help over it; closing the help brings the mapping back.
        var help = _app.OnUiAsync(() => vm.ShowHelpCommand.ExecuteAsync(CsvMappingViewModel.HelpPrefix));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ScreenHelpViewModel, what: "help open");
        var helpVm = (ScreenHelpViewModel)_app.Vm.Dialogs.Current!;
        Assert.False(string.IsNullOrWhiteSpace(helpVm.What));
        await _app.OnUiAsync(() => helpVm.CloseCommand.Execute(null));
        await help;
        await _app.WaitUntilAsync(() => ReferenceEquals(_app.Vm.Dialogs.Current, vm), what: "mapping back");

        // Import: the first row is a participant too.
        Assert.Equal(0, vm.Fields.Single(f => f.Target == BusinessLogic.Models.ImportTarget.FullName).SelectedColumn.Index);
        await _app.OnUiAsync(() => vm.ConfirmCommand.Execute(null));
        await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ImportPreviewViewModel || import.IsCompleted, what: "import preview");
        if (_app.Vm.Dialogs.Current is ImportPreviewViewModel preview)
            await _app.OnUiAsync(() => preview.ConfirmCommand.Execute(null));
        await import;
        await _app.SettleAsync();
        var people = await Core.GetRequiredService<BusinessLogic.Interfaces.IEventStore>().GetParticipantsAsync(c.Folder);
        Assert.Equal(30, people.Count);
        Assert.Contains(people, p => p.FullName == Names[0] + " Аа");
        Assert.Empty(_app.UiErrors);
    }

    private static int PreviewCells(CsvMappingView view) =>
        view.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("previewCell"));

    // The caption of every preview column (the first TextBlock in each column's head).
    private static IEnumerable<string?> ColumnCaptions(CsvMappingView view) =>
        view.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("previewHead") && b.DataContext is CsvPreviewColumn)
            .Select(b => b.GetVisualDescendants().OfType<TextBlock>().First().Text);

    private async Task OpenCompetitionAsync(string identifier)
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
}
