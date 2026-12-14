using System.Reflection;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;
using static OrientPyx.Tests.Support.CompetitionBuilder;

namespace OrientPyx.Tests.Ui;

/// <summary>«Довідка → Журнал дій» in the app: the menu command opens the page with the competition's changes, newest first.</summary>
[Collection(AppCollection.Name)]
public sealed class ActionLogUiTests
{
    private readonly HeadlessApp _app;

    public ActionLogUiTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Fact]
    public async Task MenuOpensTheLog_WithTheChanges()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_actlog"));
        await c.AddGroupAsync("Ч21", "31 32");
        await c.AddRunnerAsync("Бігун А", "5", "8100001", "Ч21", At(10, 0));
        await c.UpdateLinkAsync("Бігун А", 1, l => l.Chip = "8100009");
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenActionLogCommand.ExecuteAsync(null));
        var shell = Field<ShellViewModel>("_shell");
        await _app.WaitUntilAsync(() => shell.SelectedPage is ActionLogViewModel, what: "action log opened");
        var log = (ActionLogViewModel)shell.SelectedPage!;
        await _app.SettleAsync();

        // The chip edit, named after its runner, with the old and new value (the FSOU discount seeded on opening may be
        // newer — a system write is logged too).
        var chip = log.Rows.First(r => r.Kind == "Змінено");
        Assert.Equal("Учасник (день)", chip.Table);
        Assert.Equal("5 Бігун А", chip.Subject);
        Assert.Equal("1", chip.Day);
        Assert.Contains("Чіп: 8100001 → 8100009", chip.Details);
        Assert.Contains(log.Rows, r => r.Kind == "Додано" && r.Table == "Група" && r.Subject == "Ч21");
        await _app.ScreenshotAsync("action-log");
        Assert.Empty(_app.UiErrors);
    }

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

    private T Field<T>(string name)
    {
        var field = typeof(MainWindowViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (T)field.GetValue(_app.Vm)!;
    }
}
