using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Presentation.Views.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// «Онлайн-результати → Автоекспорт» through the real window: without a folder it does not start; with one it writes the files,
/// shows «Автоекспорт IOF» in the top-bar block and its status line, and «Зупинити» removes the activity.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class AutoExportUiTests
{
    private readonly HeadlessApp _app;

    public AutoExportUiTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Fact]
    public async Task StartWritesTheFilesWithATopBarActivity_StopRemovesIt()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_autoexp"));
        await c.AddControlsAsync(1, "S1", "31", "32", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 F1");
        await c.AddRunnerAsync("Бігун А", "1", "801", "Ч21", CompetitionBuilder.At(10, 0));
        await c.AddReadoutAsync(1, "801", "31 32", CompetitionBuilder.At(10, 0), CompetitionBuilder.At(10, 25));
        await OpenCompetitionAsync(c.Summary.Identifier);
        var loc = _app.Vm.Localization;

        await _app.OnUiAsync(() => _app.Vm.OpenOnlineResultsCommand.ExecuteAsync(null));
        var online = Assert.IsType<OnlineResultsViewModel>(Shell().SelectedPage);
        await _app.OnUiAsync(() => online.SelectedTabIndex = OnlineResultsViewModel.AutoExportTab);
        await _app.SettleAsync();
        var page = online.AutoExport;
        Assert.NotEmpty(page.ContentText);

        // The tab's «?» reaches the page's block help through the enclosing view.
        var help = await _app.OnUiAsync(() => _app.Window.GetVisualDescendants().OfType<AutoExportView>().Single()
            .GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("help")));
        Assert.Same(online.ShowBlockHelpCommand, await _app.OnUiAsync(() => help.Command));
        Assert.Equal("Help.OnlineResults.AutoExport", await _app.OnUiAsync(() => help.CommandParameter));

        // No folder: nothing starts, the log says why.
        await _app.OnUiAsync(() => page.Folder = string.Empty);
        await _app.OnUiAsync(() => page.StartCommand.ExecuteAsync(null));
        Assert.False(page.IsRunning);
        Assert.EndsWith(loc.Get("AutoExport.Log.NoFolder"), page.LogLines.Last());

        var folder = Path.Combine(TestEnvironment.Instance.DataRoot, "auto-export-ui", Guid.NewGuid().ToString("N"));
        await _app.OnUiAsync(() =>
        {
            page.Folder = folder;
            page.Prefix = "ui_";
            page.WriteResults = true;
            page.WriteStartList = true;
            page.CommandPath = string.Empty;
            page.CommandArguments = string.Empty;
        });
        Assert.Equal(string.Format(loc.Get("AutoExport.Write.Results"), "ui_results.xml"), page.ResultsLabel);

        await _app.OnUiAsync(() => page.StartCommand.ExecuteAsync(null));
        try
        {
            Assert.True(page.IsRunning);
            await _app.WaitUntilAsync(() => File.Exists(Path.Combine(folder, "ui_results.xml"))
                                            && File.Exists(Path.Combine(folder, "ui_startlist.xml")), what: "both files written");
            Checks.IsIofXml(await File.ReadAllBytesAsync(Path.Combine(folder, "ui_results.xml")));
            var activity = await _app.OnUiAsync(() =>
                _app.Vm.Activities.Activities.SingleOrDefault(a => a.Title == loc.Get("Activity.AutoExport.Title")));
            Assert.NotNull(activity);
            // The activity's ⚙ comes back to this tab.
            await _app.OnUiAsync(() =>
            {
                online.SelectedTabIndex = OnlineResultsViewModel.SiteTab;
                activity.OpenSettingsCommand.Execute(null);
            });
            await _app.WaitUntilAsync(() => online.SelectedTabIndex == OnlineResultsViewModel.AutoExportTab, what: "the auto-export tab shown");
            await _app.SettleAsync();
            await _app.WaitUntilAsync(() => page.StatusText.Contains("ui_startlist.xml") || page.StatusText.Contains("ui_results.xml"),
                what: "the status line names the written file");
            await _app.ScreenshotAsync("auto-export-running");
            await _app.OnUiAsync(() =>
            {
                foreach (var scroller in _app.Window.GetVisualDescendants().OfType<ScrollViewer>()
                             .Where(s => s.FindAncestorOfType<AutoExportView>() is not null))
                    scroller.ScrollToEnd();
            });
            await _app.SettleAsync();
            await _app.ScreenshotAsync("auto-export-running-log");
        }
        finally
        {
            await _app.OnUiAsync(() => page.StopCommand.Execute(null));
            await _app.OnUiAsync(() => online.SelectedTabIndex = OnlineResultsViewModel.SiteTab);
        }

        Assert.False(page.IsRunning);
        Assert.Equal(loc.Get("AutoExport.Status.Stopped"), page.StatusText);
        Assert.DoesNotContain(await _app.OnUiAsync(() => _app.Vm.Activities.Activities.ToList()),
            a => a.Title == loc.Get("Activity.AutoExport.Title"));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        AssertNoUiErrors();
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
