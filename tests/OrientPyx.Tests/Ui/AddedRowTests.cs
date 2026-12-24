using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// A row the user adds (<see cref="SheetTable.AddedRow"/>) is scrolled to and its first editable cell takes the focus,
/// also when the search hides it.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class AddedRowTests
{
    private readonly HeadlessApp _app;

    public AddedRowTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    private static IEventStore Store => Core.GetRequiredService<IEventStore>();

    [Fact]
    public async Task AddedChipIsShownAndFocused()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_addedchip"));
        await Store.AddRentalChipsAsync(c.Folder,
            Enumerable.Range(0, 200).Select(i => new RentalChip { Number = (8001000 + i).ToString() }).ToList());
        await OpenAsync(c.Summary.Identifier, _app.Vm.OpenChipsCommand);
        var page = Assert.IsType<ChipsViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => page.Chips.Count == 200, what: "chips shown");

        await _app.OnUiAsync(() => page.AddChipCommand.ExecuteAsync(null));
        await FocusedAsync(() => page.Chips[^1]);
        Assert.Same(page.Chips[^1], page.SelectedChip);
        await _app.ScreenshotAsync("added-chip");

        // Still without a number: the same row again, not a second blank one.
        await _app.OnUiAsync(() => page.AddChipCommand.ExecuteAsync(null));
        await FocusedAsync(() => page.Chips[^1]);
        Assert.Equal(201, page.Chips.Count);
        await _app.OnUiAsync(() => page.Chips[^1].Number = "9000001");

        // The search would hide a blank row: it is cleared.
        var table = await TableAsync("Sheet");
        var search = await _app.OnUiAsync(() => table.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "PART_Search"));
        await _app.OnUiAsync(() => search.Text = "8001005");
        await Task.Delay(600);
        await _app.SettleAsync();
        await _app.OnUiAsync(() => page.AddChipCommand.ExecuteAsync(null));
        await FocusedAsync(() => page.Chips[^1]);
        Assert.Equal(202, page.Chips.Count);
        Assert.True(string.IsNullOrEmpty(await _app.OnUiAsync(() => search.Text)));

        // Shown once: a page opened again must not jump back to it.
        Assert.Null(page.AddedRow?.Row);
        AssertNoUiErrors();
    }

    [Fact]
    public async Task AddedClubDayAndParticipantAreShownAndFocused()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_addedrows"));
        for (var i = 0; i < 60; i++)
            await Store.AddClubAsync(c.Folder, new Club { Name = $"Клуб {i:00}" });
        await OpenAsync(c.Summary.Identifier, _app.Vm.OpenClubsCommand);
        var clubs = Assert.IsType<ClubsViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => clubs.Clubs.Count == 60, what: "clubs shown");
        await _app.OnUiAsync(() => clubs.AddClubCommand.ExecuteAsync(null));
        await FocusedAsync(() => clubs.Clubs[^1]);

        await _app.OnUiAsync(() => _app.Vm.OpenGroupsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var groups = Assert.IsType<GroupsViewModel>(Shell().SelectedPage);
        for (var i = 0; i < 2; i++)
        {
            await _app.OnUiAsync(() => groups.AddGroupCommand.ExecuteAsync(null));
            await FocusedAsync(() => groups.Groups[^1]);
        }

        await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var people = Assert.IsType<ParticipantsViewModel>(Shell().SelectedPage);
        await _app.OnUiAsync(() => people.SelectedDay = people.DayOptions.First(d => d.IsRoster));
        await _app.WaitUntilAsync(() => people.IsRosterMode, what: "roster");
        await _app.SettleAsync();
        for (var i = 0; i < 40; i++)
            await _app.OnUiAsync(() => people.AddParticipantCommand.ExecuteAsync(null));
        await FocusedAsync(() => people.Roster[^1]);
        await _app.ScreenshotAsync("added-roster");

        await _app.OnUiAsync(() => people.SelectedDay = people.DayOptions.First(d => !d.IsRoster));
        await _app.WaitUntilAsync(() => people.IsDayMode, what: "day grid");
        await _app.SettleAsync();
        var before = people.Participants.Count;
        await _app.OnUiAsync(() => people.AddParticipantCommand.ExecuteAsync(null));
        await _app.WaitUntilAsync(() => people.Participants.Count == before + 1, what: "participant added");
        await FocusedAsync(() => people.Participants[^1]);
        await _app.ScreenshotAsync("added-participant");
        AssertNoUiErrors();
    }

    // The focus is on a cell of the row, and that cell lies inside the table's viewport.
    private async Task FocusedAsync(Func<object> row)
    {
        await _app.SettleAsync();
        try
        {
            await _app.WaitUntilAsync(() => FocusedCell() is { } cell && ReferenceEquals(cell.DataContext, row()) && IsOnScreen(cell),
                what: "the added row focused");
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"{ex.Message}; {await _app.OnUiAsync(() => Describe(row()))}", ex);
        }
    }

    // What the table and the focus look like when the wait above fails.
    private string Describe(object row)
    {
        var focused = _app.Window.FocusManager?.GetFocusedElement();
        var table = _app.Window.GetVisualDescendants().OfType<SheetTable>().First(t => t.IsEffectivelyVisible);
        var body = table.GetVisualDescendants().OfType<ListBox>().First();
        var cell = FocusedCell();
        return $"focused {focused?.GetType().Name ?? "nothing"}, cell of the row {ReferenceEquals(cell?.DataContext, row)}, "
            + $"on screen {(cell is null ? null : IsOnScreen(cell))}, selected {ReferenceEquals(table.SelectedItem, row)}, "
            + $"request pending {table.AddedRow?.Row is not null}, row realized {body.ContainerFromItem(row) is not null}, "
            + $"offset {body.Scroll?.Offset.Y:0} of {body.Scroll?.Extent.Height:0}, viewport {body.Scroll?.Viewport.Height:0}, "
            + $"window active {_app.Window.IsActive}, busy {_app.Vm.Busy.IsBusy}";
    }

    private Control? FocusedCell() =>
        (_app.Window.FocusManager?.GetFocusedElement() as Control)?.GetSelfAndVisualAncestors().OfType<Decorator>().FirstOrDefault(d => d.GetType().Name == "SheetCell");

    private static bool IsOnScreen(Control cell)
    {
        var body = cell.GetVisualAncestors().OfType<ListBox>().First();
        return cell.TranslatePoint(new Point(0, cell.Bounds.Height / 2), body) is { } p && p.Y > 0 && p.Y < body.Bounds.Height;
    }

    private async Task OpenAsync(string identifier, IAsyncRelayCommand page)
    {
        await OpenCompetitionAsync(identifier);
        await _app.OnUiAsync(() => page.ExecuteAsync(null));
        await _app.SettleAsync();
    }

    private Task<SheetTable> TableAsync(string name) => _app.OnUiAsync(() =>
        _app.Window.GetVisualDescendants().OfType<SheetTable>().Single(t => t.Name == name && t.IsEffectivelyVisible));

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
