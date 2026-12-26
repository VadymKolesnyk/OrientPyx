using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// The IOF XML export page in its two modes: «Старт → Стартовий протокол (IOF XML)» and
/// «Результати → Результати й спліти (IOF XML)» open the one page with their own title, text and help; the relay-legs
/// option shows only in results with a relay group. «Групи → Експорт дистанцій (IOF XML)» builds the day's CourseData.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class IofExportModesUiTests
{
    private readonly HeadlessApp _app;

    public IofExportModesUiTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Fact]
    public async Task EachModeHasItsTitleHelpAndOptions_AndTheGroupsPageExportsTheCourses()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_iofmodes"));
        await c.AddControlsAsync(1, "S1", "31", "32", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 F1");
        await c.AddGroupAsync("Е", "S1 31 32 F1", s => { s.DisciplineOverride = DisciplineId.Relay; s.LegCount = 2; });
        await OpenCompetitionAsync(c.Summary.Identifier);
        var loc = _app.Vm.Localization;

        await _app.OnUiAsync(() => _app.Vm.OpenIofStartListCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<IofExportViewModel>(Shell().SelectedPage);
        Assert.Equal(IofListKind.StartList, page.Kind);
        Assert.Equal(loc.Get("Page.IofStartList.Title"), page.Title);
        Assert.Equal(loc.Get("Page.IofStartList.Text"), page.Text);
        Assert.Equal("Help.IofStartList", page.HelpKeyPrefix);
        await _app.WaitUntilAsync(() => page.HasRelayGroups, what: "relay group seen");
        Assert.False(page.ShowRelayLegsOption);                                   // start list: no legs option
        await _app.ScreenshotAsync("iof-mode-start");

        await _app.OnUiAsync(() => _app.Vm.OpenIofExportCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        Assert.Same(page, Shell().SelectedPage);
        Assert.Equal(IofListKind.ResultList, page.Kind);
        Assert.Equal(loc.Get("Page.IofExport.Title"), page.Title);
        Assert.Equal("Help.IofExport", page.HelpKeyPrefix);
        Assert.True(page.ShowRelayLegsOption);
        await _app.ScreenshotAsync("iof-mode-results");

        // «Учасники → Експорт → Заявки (IOF XML)»: the additional data is one tick of every mode, on by default.
        Assert.True(page.IncludeExtensions);
        await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var participants = Assert.IsType<ParticipantsViewModel>(Shell().SelectedPage);
        await _app.OnUiAsync(participants.OpenEntriesExport);
        await _app.WaitUntilAsync(() => Shell().SelectedPage == page, what: "entries export opened");
        await _app.SettleAsync();
        Assert.Equal(IofListKind.EntryList, page.Kind);
        Assert.Equal(loc.Get("Page.IofEntryList.Title"), page.Title);
        Assert.Equal("Help.IofEntryList", page.HelpKeyPrefix);
        Assert.True(page.IncludeExtensions);
        // The choice of the data: the result's own is not offered here; an unticked one stays so in every mode.
        Assert.DoesNotContain(page.ExtensionFields, f => f.Id == IofExtensions.AwardedRank);
        Assert.All(page.ExtensionFields, f => Assert.True(f.IsSelected));
        await _app.OnUiAsync(() => page.ExtensionFields.Single(f => f.Id == IofExtensions.Coach).IsSelected = false);
        Assert.False(page.ShowRelayLegsOption);
        await _app.ScreenshotAsync("iof-mode-entries");
        var entries = await await _app.OnUiAsync(() => page.GenerateAsync());
        Assert.NotNull(entries);
        Checks.IsIofXml(entries.Bytes);
        await _app.OnUiAsync(() => page.IncludeExtensions = false);
        await _app.SettleAsync();
        await _app.OnUiAsync(() => _app.Vm.OpenIofExportCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        Assert.False(page.IncludeExtensions);
        await _app.OnUiAsync(() => page.IncludeExtensions = true);
        await _app.WaitUntilAsync(() => page.ExtensionFields.Any(f => f.Id == IofExtensions.AwardedRank), what: "result data offered");
        Assert.Equal([IofExtensions.Coach], page.ExtensionFields.Where(f => !f.IsSelected).Select(f => f.Id));
        await _app.SettleAsync();
        await _app.OnUiAsync(() => _app.Window.GetVisualDescendants().OfType<CheckBox>()
            .Last(b => b.DataContext is IofFieldToggle).BringIntoView());
        await _app.SettleAsync();
        await _app.ScreenshotAsync("iof-mode-results-fields");
        await _app.OnUiAsync(participants.OpenEntriesExport);
        await _app.WaitUntilAsync(() => page.IsEntryList, what: "entries export opened again");
        await _app.SettleAsync();
        Assert.True(page.IncludeExtensions);

        await _app.OnUiAsync(() => _app.Vm.OpenGroupsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var groups = Assert.IsType<GroupsViewModel>(Shell().SelectedPage);
        var export = await await _app.OnUiAsync(() => groups.ExportCourseDataAsync());
        Assert.NotNull(export);
        Checks.IsIofXml(export.Bytes);
        Assert.EndsWith(".xml", export.SuggestedFileName);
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
