using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// «Чіпи» with the auto-read on: the chip just read is selected and scrolled to — a new one (rows are sorted by number,
/// so it lands in the middle), one already in the base, and the same one again after the user scrolled away. What the
/// file held before the watch started moves nothing.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ChipsAutoReadTests
{
    private readonly HeadlessApp _app;

    public ChipsAutoReadTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    private static IEventStore Store => Core.GetRequiredService<IEventStore>();

    [Fact]
    public async Task ReadChipIsSelectedAndScrolledTo()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_chipread"));
        await Store.AddRentalChipsAsync(c.Folder,
            Enumerable.Range(0, 200).Select(i => new RentalChip { Number = (8001000 + i * 2).ToString() }).ToList());
        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.OnUiAsync(() => _app.Vm.OpenChipsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<ChipsViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => page.Chips.Count == 200, what: "chips shown");
        var table = await _app.OnUiAsync(() =>
            _app.Window.GetVisualDescendants().OfType<SheetTable>().Single(t => t.Name == "Sheet" && t.IsEffectivelyVisible));

        var path = Path.Combine(Path.GetTempPath(), $"orientpyx-chips-{Guid.NewGuid():N}.csv");
        await File.WriteAllTextAsync(path, new SportIdentCsvReadoutParser().NewFileHeader + Line(1, "8001390"));
        try
        {
            await _app.OnUiAsync(() =>
            {
                page.AutoReadFilePath = path;
                page.AutoReadEnabled = true;
            });
            await Task.Delay(1500);
            await _app.SettleAsync();
            Assert.Null(await _app.OnUiAsync(() => page.SelectedChip));

            // A new chip, sorted into the middle.
            await File.AppendAllTextAsync(path, Line(2, "8001301"));
            await ShownAsync(page, table, "8001301");
            Assert.Equal(201, page.Chips.Count);

            // One the base already has.
            await File.AppendAllTextAsync(path, Line(3, "8001010"));
            await ShownAsync(page, table, "8001010");
            Assert.Equal(201, page.Chips.Count);

            // The same one again, after scrolling away.
            await _app.OnUiAsync(() => Body(table).ScrollIntoView(200));
            await _app.SettleAsync();
            Assert.False(await _app.OnUiAsync(() => IsOnScreen(table, page.SelectedChip!)));
            await File.AppendAllTextAsync(path, Line(4, "8001010"));
            await ShownAsync(page, table, "8001010");
            await _app.ScreenshotAsync("chips-auto-read");
            await _app.OnUiAsync(() => page.IsAutoReadExpanded = true);
            await _app.SettleAsync();
            await _app.ScreenshotAsync("chips-auto-read-expanded");
            await _app.OnUiAsync(() => page.IsAutoReadExpanded = false);
        }
        finally
        {
            await _app.OnUiAsync(() => page.AutoReadEnabled = false);
            File.Delete(path);
        }
        AssertNoUiErrors();
    }

    /// <summary>The start button closes the source row (SPORTident) or the file row (SportTime, no source row); the
    /// top-bar popup offers either pause or resume, never an empty button.</summary>
    [Fact]
    public async Task StartButtonIsShownOnceForEachSystemAndThePopupHasNoEmptyButton()
    {
        var settings = Core.GetRequiredService<IAppSettingsService>();
        var original = await settings.GetReadoutTypeAsync();
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_chipstart"));
        await OpenCompetitionAsync(c.Summary.Identifier);
        ChipsViewModel? page = null;
        try
        {
            foreach (var type in new[] { ReadoutType.SportTime, ReadoutType.SportIdent })
            {
                await settings.SaveReadoutTypeAsync(type);
                await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
                await _app.SettleAsync();
                await _app.OnUiAsync(() => _app.Vm.OpenChipsCommand.ExecuteAsync(null));
                await _app.SettleAsync();
                page = Assert.IsType<ChipsViewModel>(Shell().SelectedPage);
                await _app.OnUiAsync(() => page.IsAutoReadExpanded = true);
                await _app.WaitUntilAsync(() => page.ReadoutSource.IsSportIdent == (type == ReadoutType.SportIdent), what: "timing system applied");
                await _app.SettleAsync();
                var shown = await _app.OnUiAsync(() => _app.Window.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.Name is "StartButton" or "FileStartButton" && b.IsEffectivelyVisible).Select(b => b.Name).ToList());
                Assert.Equal([type == ReadoutType.SportIdent ? "StartButton" : "FileStartButton"], shown);
                await _app.ScreenshotAsync($"chips-start-{type}");
                await _app.OnUiAsync(() => page.AutoReadEnabled = true);
                await _app.SettleAsync();
                await _app.ScreenshotAsync($"chips-stop-{type}");
                await _app.OnUiAsync(() => page.AutoReadEnabled = false);
            }

            await _app.OnUiAsync(() => page!.StartStopAutoReadCommand.Execute(null));
            Assert.True(page!.AutoReadEnabled);
            await _app.SettleAsync();
            await _app.ScreenshotAsync("chips-started");

            var activities = await _app.OnUiAsync(() => _app.Window.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Flyout is Flyout && ToolTip.GetTip(b) as string == _app.Vm.Localization.Get("Activity.Title")));
            await _app.OnUiAsync(() => activities.Flyout!.ShowAt(activities));
            await _app.SettleAsync();
            Assert.Equal(["Activity.Pause", "Activity.Stop", "Activity.OpenSettings"], await PopupButtonsAsync(activities, "running"));
            await _app.OnUiAsync(() => _app.Vm.Activities.Activities.Single().TogglePauseCommand.Execute(null));
            await _app.SettleAsync();
            Assert.Equal(["Activity.Resume", "Activity.Stop", "Activity.OpenSettings"], await PopupButtonsAsync(activities, "paused"));
            await _app.OnUiAsync(() => activities.Flyout!.Hide());
        }
        finally
        {
            await _app.OnUiAsync(() =>
            {
                if (page is null)
                    return;
                page.AutoReadEnabled = false;
                page.IsAutoReadExpanded = false;
            });
            await settings.SaveReadoutTypeAsync(original);
        }
        Assert.False(page!.AutoReadEnabled);
        AssertNoUiErrors();
    }

    [Fact]
    public async Task DeletedChipStaysDeletedAndTheFilesOldChipsAreOffered()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_chipdeleted"));
        await Store.AddRentalChipsAsync(c.Folder,
            Enumerable.Range(0, 8).Select(i => new RentalChip { Number = (8001000 + i).ToString(), Note = "Прокат" }).ToList());
        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.OnUiAsync(() => _app.Vm.OpenChipsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<ChipsViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => page.Chips.Count == 8, what: "chips shown");
        var dir = Directory.CreateTempSubdirectory("orientpyx-chips-").FullName;
        var path = Path.Combine(dir, "rentchip.csv");
        await File.WriteAllTextAsync(path, new SportIdentCsvReadoutParser().NewFileHeader
            + Line(1, "8001002") + Line(2, "8001020") + Line(3, "8001021") + Line(4, "8001022"));
        try
        {
            await _app.OnUiAsync(() => { page.AutoReadFilePath = path; page.AutoReadEnabled = true; });
            await _app.WaitUntilAsync(() => page.HasPendingFileChips, what: "old chips offered");
            await _app.SettleAsync();
            Assert.Equal(8, page.Chips.Count);
            await _app.ScreenshotAsync("chips-pending-start");
            await _app.OnUiAsync(() => page.AddPendingFileChipsCommand.ExecuteAsync(null));
            await _app.SettleAsync();
            Assert.Equal(11, page.Chips.Count);
            Assert.False(page.HasPendingFileChips);
            await File.AppendAllTextAsync(path, Line(5, "8001030"));
            await _app.WaitUntilAsync(() => page.SelectedChip?.Number == "8001030", what: "new chip");
            await _app.SettleAsync();
            await _app.ScreenshotAsync("chips-pending-read");
            await _app.OnUiAsync(() => page.DeleteSelectedChipAsync(skipConfirm: true));
            await Task.Delay(3500);
            await _app.SettleAsync();
            Assert.DoesNotContain(page.Chips, r => r.Number == "8001030");
            await _app.ScreenshotAsync("chips-pending-deleted");
            await File.AppendAllTextAsync(path, Line(6, "8001030"));
            await _app.WaitUntilAsync(() => page.SelectedChip?.Number == "8001030", what: "read again");
            await _app.OnUiAsync(() => page.DeleteSelectedChipAsync(skipConfirm: true));
            await _app.OnUiAsync(() => page.AutoReadEnabled = false);
            await _app.OnUiAsync(() => page.AutoReadEnabled = true);
            await _app.WaitUntilAsync(() => page.HasPendingFileChips, what: "deleted chip offered after a restart");
            await _app.SettleAsync();
            Assert.Equal(11, page.Chips.Count);
            await _app.ScreenshotAsync("chips-pending-restart");
        }
        finally
        {
            await _app.OnUiAsync(() => page.AutoReadEnabled = false);
            Directory.Delete(dir, recursive: true);
        }
        AssertNoUiErrors();
    }

    /// <summary>The old row of a renumbered chip, or of a cleared base, brings nothing back; what was read during a pause
    /// is added on resume, and «Не додавати» hides the offer.</summary>
    [Fact]
    public async Task RenumberedAndClearedChipsStayAwayAndAPauseLosesNothing()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_chippause"));
        await OpenCompetitionAsync(c.Summary.Identifier);
        await _app.OnUiAsync(() => _app.Vm.OpenChipsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<ChipsViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => page.Chips.Count == 0, what: "empty base shown");
        var dir = Directory.CreateTempSubdirectory("orientpyx-chips-").FullName;
        var path = Path.Combine(dir, "rentchip.csv");
        await File.WriteAllTextAsync(path, new SportIdentCsvReadoutParser().NewFileHeader + Line(1, "8001001"));
        async Task<List<string>> StoredAsync() =>
            (await Store.GetRentalChipsAsync(c.Folder)).Select(x => x.Number).Order().ToList();
        try
        {
            await _app.OnUiAsync(() => { page.AutoReadFilePath = path; page.AutoReadEnabled = true; });
            await _app.WaitUntilAsync(() => page.HasPendingFileChips, what: "old chip offered");
            await _app.OnUiAsync(() => page.DismissPendingFileChipsCommand.Execute(null));
            Assert.False(page.HasPendingFileChips);

            await File.AppendAllTextAsync(path, Line(2, "8001002"));
            await _app.WaitUntilAsync(() => page.SelectedChip?.Number == "8001002", what: "chip read");
            await _app.OnUiAsync(() => page.SelectedChip!.Number = "8001003");
            await Task.Delay(3500);
            Assert.Equal(["8001003"], await StoredAsync());

            await _app.OnUiAsync(() => _app.Vm.Activities.Activities.Single().TogglePauseCommand.Execute(null));
            await File.AppendAllTextAsync(path, Line(3, "8001004"));
            await Task.Delay(2500);
            Assert.Equal(["8001003"], await StoredAsync());
            await _app.OnUiAsync(() => _app.Vm.Activities.Activities.Single().TogglePauseCommand.Execute(null));
            await _app.WaitUntilAsync(() => page.SelectedChip?.Number == "8001004", what: "chip read during the pause");
            Assert.Equal(["8001003", "8001004"], await StoredAsync());

            await Store.DeleteAllRentalChipsAsync(c.Folder);
            await Task.Delay(2500);
            Assert.Empty(await StoredAsync());
        }
        finally
        {
            await _app.OnUiAsync(() => page.AutoReadEnabled = false);
            Directory.Delete(dir, recursive: true);
        }
        AssertNoUiErrors();
    }

    // The keys of the popup's visible buttons in order; an unknown or missing text fails the lookup.
    private Task<List<string>> PopupButtonsAsync(Button owner, string state) => _app.OnUiAsync(() =>
    {
        string[] keys = ["Activity.Pause", "Activity.Resume", "Activity.Stop", "Activity.OpenSettings"];
        var content = (Control)((Flyout)owner.Flyout!).Content!;
        var buttons = content.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
        Assert.Single(buttons.Select(b => b.TranslatePoint(default, content)!.Value.Y).Distinct());
        var dir = Environment.GetEnvironmentVariable("ORIENTPYX_POPUP_SHOTS");
        if (!string.IsNullOrEmpty(dir))
            TopLevel.GetTopLevel(content)!.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"popup-{state}.png"));
        return buttons.Select(b => keys.Single(k => _app.Vm.Localization.Get(k) == b.Content as string)).ToList();
    });

    private static string Line(int no, string chip) => $"{no};2026-12-23 10:00:{no:00};{chip};\r\n";

    private async Task ShownAsync(ChipsViewModel page, SheetTable table, string number)
    {
        await _app.WaitUntilAsync(() => page.SelectedChip?.Number == number && IsOnScreen(table, page.SelectedChip),
            what: $"{number} selected and on screen");
        await _app.SettleAsync();
        Assert.True(await _app.OnUiAsync(() => IsOnScreen(table, page.SelectedChip!)), $"{number} left the screen");
    }

    /// <summary>«Зчитка на фініші» has the same start button: one for each system, and it starts and stops the watch.</summary>
    [Fact]
    public async Task FinishPageStartButtonIsShownOnceAndStartsAndStops()
    {
        var settings = Core.GetRequiredService<IAppSettingsService>();
        var original = await settings.GetReadoutTypeAsync();
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_finishstart"));
        await OpenCompetitionAsync(c.Summary.Identifier);
        FinishReadViewModel? page = null;
        var folder = Directory.CreateTempSubdirectory("orientpyx-finish-").FullName;
        try
        {
            foreach (var type in new[] { ReadoutType.SportTime, ReadoutType.SportIdent })
            {
                await settings.SaveReadoutTypeAsync(type);
                await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
                await _app.SettleAsync();
                await _app.OnUiAsync(() => _app.Vm.OpenFinishReadCommand.ExecuteAsync(null));
                await _app.SettleAsync();
                page = Assert.IsType<FinishReadViewModel>(Shell().SelectedPage);
                await _app.OnUiAsync(() =>
                {
                    page.AutoReadFilePath = Path.Combine(folder, $"{type}.csv");
                    page.IsAutoReadExpanded = true;
                });
                await _app.WaitUntilAsync(() => page.ReadoutSource.IsSportIdent == (type == ReadoutType.SportIdent), what: "timing system applied");
                await _app.SettleAsync();
                var shown = await _app.OnUiAsync(() => _app.Window.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.Name is "StartButton" or "FileStartButton" && b.IsEffectivelyVisible).ToList());
                var button = Assert.Single(shown);
                Assert.Equal(type == ReadoutType.SportIdent ? "StartButton" : "FileStartButton", await _app.OnUiAsync(() => button.Name));
                await _app.ScreenshotAsync($"finish-start-{type}");

                await _app.OnUiAsync(() => button.Command!.Execute(null));
                await _app.WaitUntilAsync(() => page.ShowAutoReadSummary, what: "the watch runs, the panel folded");
                await _app.OnUiAsync(() => page.IsAutoReadExpanded = true);
                await _app.SettleAsync();
                await _app.ScreenshotAsync($"finish-stop-{type}");
                await _app.OnUiAsync(() => button.Command!.Execute(null));
                Assert.False(page.AutoReadEnabled);
            }
        }
        finally
        {
            await _app.OnUiAsync(() =>
            {
                if (page is not null)
                    page.AutoReadEnabled = false;
            });
            await settings.SaveReadoutTypeAsync(original);
            Directory.Delete(folder, recursive: true);
        }
        AssertNoUiErrors();
    }

    private static ListBox Body(SheetTable table) =>
        table.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "PART_Body");

    private static bool IsOnScreen(SheetTable table, object row)
    {
        var body = Body(table);
        return body.ContainerFromItem(row) is { } container
               && container.TranslatePoint(default, body) is { } at
               && at.Y >= -1 && at.Y + container.Bounds.Height <= body.Bounds.Height + 1;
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
        Assert.Fail("The UI thread reported an exception:" + Environment.NewLine + text);
    }
}
