using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// Ctrl+C on the «Статус» column of «Мандатка» copies what the cell shows — the status (OK / DSQ / …) of a finished or
/// manually ruled runner, nothing before the finish — also for the rows scrolled out of view, never the dropdown's
/// «(автоматично)» / «(OK — автоматично)» (as the day grid copies it).
/// </summary>
[Collection(AppCollection.Name)]
public sealed class StatusCopyUiTests
{
    private readonly HeadlessApp _app;
    private readonly ITestOutputHelper _output;

    public StatusCopyUiTests(HeadlessApp app, ITestOutputHelper output)
    {
        _app = app;
        _output = output;
    }

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    private static TimeSpan T(int h, int m, int s = 0) => CompetitionBuilder.At(h, m, s);

    [Fact]
    public async Task RosterCopiesTheShownStatusForRowsOutOfView()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_strost"));
        await c.AddControlsAsync(1, "31");
        await c.AddGroupAsync("Ч21", "31");
        for (var i = 1; i <= 40; i++)
        {
            var chip = (1000 + i).ToString();
            await c.AddRunnerAsync($"Бігун {i:00}", i.ToString(), chip, "Ч21", T(10, 0),
                configureDay: i == 40 ? l => l.ResultStatusOverride = FinishStatus.Dsq : null);
            if (i % 2 == 1)
                await c.AddReadoutAsync(1, chip, "31", T(10, 0), T(10, 20 + i));
        }
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<ParticipantsViewModel>(Shell().SelectedPage);
        await _app.OnUiAsync(() => page.SelectedDay = page.DayOptions.First(d => d.IsRoster));
        await _app.SettleAsync();
        await _app.WaitUntilAsync(() => page.IsRosterMode && page.Roster.Count == 40
            && page.Roster.Count(r => r.Days[0].ResultStatusText == "OK") == 20, what: "40 roster rows, 20 of them OK");

        var (width, height) = await _app.OnUiAsync(() => (_app.Window.Width, _app.Window.Height));
        await _app.OnUiAsync(() => { _app.Window.Width = 1100; _app.Window.Height = 520; });
        await _app.SettleAsync();
        await _app.SettleAsync();
        try
        {
            var table = await _app.OnUiAsync(() =>
                _app.Window.GetVisualDescendants().OfType<SheetTable>().Single(t => t.Name == "RosterTable"));
            await _app.WaitUntilAsync(() => table.VisibleItems.Count == 40, what: "roster shows the rows");
            await _app.SettleAsync();

            // Select a cell, Ctrl+A (the whole view — most rows are not realized), Ctrl+C.
            var number = await _app.OnUiAsync(() => CellCenter(table, 0, "number"));
            await _app.OnUiAsync(() => _app.Window.MouseDown(number, MouseButton.Left));
            await _app.OnUiAsync(() => _app.Window.MouseUp(number, MouseButton.Left));
            await _app.SettleAsync();
            await _app.OnUiAsync(() => _app.Window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a"));
            await _app.SettleAsync();
            await _app.OnUiAsync(() => _app.Window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c"));
            await _app.SettleAsync();

            var text = await await _app.OnUiAsync(() => _app.Window.Clipboard!.TryGetTextAsync()) ?? string.Empty;
            var lines = text.Split('\n');
            _output.WriteLine($"{lines.Length} lines; first: [{lines[0]}]; last: [{lines[^1]}]");
            Assert.Equal(40, lines.Length);
            Assert.DoesNotContain("автоматично", text);
            var cells = lines.SelectMany(l => l.Split('\t')).ToList();
            Assert.Equal(20, cells.Count(v => v == "OK"));
            Assert.Equal(1, cells.Count(v => v == "DSQ"));
        }
        finally
        {
            await _app.OnUiAsync(() => { _app.Window.Width = width; _app.Window.Height = height; });
            await _app.SettleAsync();
        }
        AssertNoUiErrors();
    }

    private static Control Cell(SheetTable table, int rowIndex, string columnKey)
    {
        var row = table.VisibleItems[rowIndex];
        foreach (var d in table.GetVisualDescendants())
        {
            if (d.GetType().Name != "SheetCell" || d is not Control cell || !ReferenceEquals(cell.DataContext, row))
                continue;
            var column = d.GetType().GetProperty("Column")!.GetValue(d)!;
            var matches = columnKey == "number"
                ? column.GetType().GetProperty("ShowCount")!.GetValue(column) is true
                : string.Equals((string?)column.GetType().GetProperty("Key")!.GetValue(column), columnKey, StringComparison.Ordinal);
            if (matches)
                return cell;
        }
        throw new InvalidOperationException($"no realized cell for row {rowIndex} / column {columnKey}");
    }

    private static Point CellCenter(SheetTable table, int rowIndex, string columnKey)
    {
        var cell = Cell(table, rowIndex, columnKey);
        var centre = new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2);
        return cell.TranslatePoint(centre, TopLevel.GetTopLevel(table)!) ?? throw new InvalidOperationException("cell not in the tree");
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
