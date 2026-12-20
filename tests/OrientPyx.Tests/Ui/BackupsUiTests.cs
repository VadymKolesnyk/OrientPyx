using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// «Файл → Резервні копії» through the real window: the «Увімкнено» switch is disabled without a folder, choosing a folder
/// does not switch the copies on, switching on starts them (top-bar activity, the first copy), «Зробити копію зараз» adds a
/// marked copy, «Відновити…» opens the import window, and switching off keeps the folder and removes the activity.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class BackupsUiTests
{
    private readonly HeadlessApp _app;

    public BackupsUiTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Fact]
    public async Task FolderDoesNotSwitchItOn_TheSwitchDoes_ManualCopyAndRestore()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_backup"));
        await c.AddControlsAsync(1, "S1", "31", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 F1");
        await c.AddRunnerAsync("Бігун А", "1", "801", "Ч21", CompetitionBuilder.At(10, 0));
        var id = c.Summary.Identifier;
        var settingsService = Core.GetRequiredService<IAppSettingsService>();
        var before = await settingsService.GetAutoBackupSettingsAsync();
        var service = Field<AutoBackupService>("_autoBackup");
        var loc = _app.Vm.Localization;
        var folder = Path.Combine(TestEnvironment.Instance.DataRoot, "backups-ui", Guid.NewGuid().ToString("N"));
        try
        {
            await settingsService.SaveAutoBackupSettingsAsync(new AutoBackupSettings());
            await OpenCompetitionAsync(id);
            await _app.OnUiAsync(() => _app.Vm.OpenBackupsCommand.ExecuteAsync(null));
            await _app.SettleAsync();
            var page = Assert.IsType<BackupsViewModel>(Shell().SelectedPage);
            Assert.Equal(loc.Get("Page.Backups.Title"), page.Title);
            Assert.Equal("Help.Backups", page.HelpKeyPrefix);
            Assert.False(page.Enabled);

            // No folder: the switch cannot be touched.
            await _app.OnUiAsync(() => page.Folder = string.Empty);
            await _app.SettleAsync();
            Assert.False(page.HasFolder);
            Assert.False(await _app.OnUiAsync(() => EnabledSwitch().IsEnabled));

            // A folder: the switch is available, but the copies stay off — nothing is saved as «on», nothing is copied.
            await _app.OnUiAsync(() => page.Folder = folder);
            await _app.SettleAsync();
            Assert.True(await _app.OnUiAsync(() => EnabledSwitch().IsEnabled));
            Assert.False(page.Enabled);
            await _app.WaitUntilAsync(() => settingsService.GetAutoBackupSettingsAsync().GetAwaiter().GetResult().Folder == folder,
                what: "the folder saved");
            var stored = await settingsService.GetAutoBackupSettingsAsync();
            Assert.False(stored.Enabled);
            Assert.False(service.IsRunning);
            Assert.DoesNotContain(await _app.OnUiAsync(() => _app.Vm.Activities.Activities.ToList()),
                a => a.Title == loc.Get("Activity.AutoBackup.Title"));
            Assert.False(Directory.Exists(Path.Combine(folder, id)));
            Assert.Equal(loc.Get("AutoBackup.State.Off"), page.StatusText);

            // The switch: the activity appears and the first copy is made.
            await _app.OnUiAsync(() => page.Enabled = true);
            await _app.WaitUntilAsync(() => service.IsRunning, what: "the copies running");
            await _app.WaitUntilAsync(() => page.Backups.Count >= 1, TimeSpan.FromSeconds(30), "the first copy listed");
            Assert.True((await settingsService.GetAutoBackupSettingsAsync()).Enabled);
            Assert.Contains(await _app.OnUiAsync(() => _app.Vm.Activities.Activities.ToList()),
                a => a.Title == loc.Get("Activity.AutoBackup.Title"));
            Assert.Single(Directory.GetFiles(Path.Combine(folder, id), "*.opyx"));
            await _app.ScreenshotAsync("backups-page");

            // «Зробити копію зараз»: a marked [вручну] copy.
            await _app.OnUiAsync(() => page.BackupNowCommand.ExecuteAsync(null));
            await _app.WaitUntilAsync(() => page.Backups.Any(b => b.File.Kind == BackupKind.Manual), what: "the manual copy listed");
            Assert.Contains(Directory.GetFiles(Path.Combine(folder, id)), f => f.EndsWith("[вручну].opyx", StringComparison.Ordinal));
            Assert.Equal(loc.Get("Backups.Kind.Manual"), page.Backups.First(b => b.File.Kind == BackupKind.Manual).KindText);

            // «Відновити…»: the import window opens for that copy (the competition exists, so it offers to replace it).
            var manual = page.Backups.First(b => b.File.Kind == BackupKind.Manual);
            _ = _app.OnUiAsync(() => page.RestoreCommand.Execute(manual));
            await _app.WaitUntilAsync(() => _app.Vm.Dialogs.Current is ImportEventViewModel, what: "the import window");
            var dialog = (ImportEventViewModel)_app.Vm.Dialogs.Current!;
            Assert.Equal(id, dialog.ArchiveIdentifier);
            Assert.True(dialog.IdentifierExists);
            await _app.OnUiAsync(() => dialog.CancelCommand.Execute(null));
            await _app.SettleAsync();

            // Off again: the folder stays, the activity goes.
            await _app.OnUiAsync(() => page.Enabled = false);
            await _app.WaitUntilAsync(() => !service.IsRunning, what: "the copies stopped");
            var off = await settingsService.GetAutoBackupSettingsAsync();
            Assert.False(off.Enabled);
            Assert.Equal(folder, off.Folder);
            Assert.DoesNotContain(await _app.OnUiAsync(() => _app.Vm.Activities.Activities.ToList()),
                a => a.Title == loc.Get("Activity.AutoBackup.Title"));
            Assert.Equal(loc.Get("AutoBackup.State.Off"), page.StatusText);
            AssertNoUiErrors();
        }
        finally
        {
            service.Stop();
            await settingsService.SaveAutoBackupSettingsAsync(before);
        }
    }

    private ToggleSwitch EnabledSwitch() =>
        _app.Window.GetVisualDescendants().OfType<ToggleSwitch>().Single(s => s.Name == "EnabledSwitch");

    private T Field<T>(string name) =>
        (T)typeof(MainWindowViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(_app.Vm)!;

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

    private ShellViewModel Shell() => Field<ShellViewModel>("_shell");

    private void AssertNoUiErrors()
    {
        if (_app.UiErrors.Count == 0)
            return;
        var text = string.Join(Environment.NewLine, _app.UiErrors.Select(e => e.ToString()));
        _app.UiErrors.Clear();
        Assert.Fail("UI errors: " + text);
    }
}
