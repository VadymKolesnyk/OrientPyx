using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.Localization;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Presentation.Views.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// What a small window (or a large interface size) changes: short button captions, smaller margins, large dialogs over
/// the whole window. And the parts that give their room to the tables: the splits panel opened by a double click, the
/// foldable reading card of «Здача чіпів», the low course editor of «Групи».
/// </summary>
[Collection(AppCollection.Name)]
public sealed class CompactUiTests
{
    private readonly HeadlessApp _app;

    public CompactUiTests(HeadlessApp app) => _app = app;

    [Fact]
    public async Task SmallWindowShortensCaptionsAndFillsItWithALargeDialog()
    {
        await OpenCompetitionAsync(TestEnvironment.Instance.SyntheticId);
        await _app.OnUiAsync(() => _app.Vm.OpenGroupsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var loc = TestEnvironment.Instance.Services.GetRequiredService<ILocalizationService>();
        var dialogs = (DialogService)_app.Vm.Dialogs;
        var scale = _app.Vm.UiScale;
        var (width, height) = await _app.OnUiAsync(() => (_app.Window.Width, _app.Window.Height));
        try
        {
            await ResizeAsync(1200, 800);
            Assert.Equal(loc.Get("Groups.Add"), await AddCaptionAsync());
            await _app.OnUiAsync(() => dialogs.Current = new ConfirmDialogViewModel(loc, "ChipReturn.Reset.ConfirmTitle", "ChipReturn.Reset.ConfirmMessage"));
            await _app.SettleAsync();
            var question = await CardSizeAsync<ConfirmDialogView>();

            await ResizeAsync(760, 480);
            Assert.Equal(loc.Get("Common.Short.Add"), await AddCaptionAsync());
            // A short question stays a card.
            Assert.Equal(question.Width, (await CardSizeAsync<ConfirmDialogView>()).Width, 1);

            // A dialog taller than the window takes all of it, but for the margin.
            await _app.OnUiAsync(() => dialogs.Current = new CoursePatternHelpViewModel(loc));
            await _app.SettleAsync();
            var help = await CardSizeAsync<CoursePatternHelpView>();
            Assert.Equal(760 - 12, help.Width, 1);

            await ResizeAsync(1200, 800);
            Assert.InRange((await CardSizeAsync<CoursePatternHelpView>()).Width, 480, 620);
            await _app.OnUiAsync(() => dialogs.Current = null);

            // The same through the interface size.
            await _app.OnUiAsync(() => scale.SetScaleAsync(1.5));
            await _app.SettleAsync();
            Assert.Equal(loc.Get("Common.Short.Add"), await AddCaptionAsync());
        }
        finally
        {
            await _app.OnUiAsync(() => dialogs.Current = null);
            await _app.OnUiAsync(() => scale.SetScaleAsync(1.0));
            await ResizeAsync(width, height);
        }
        AssertNoUiErrors();
    }

    [Fact]
    public async Task SplitsOpenByADoubleClickAndFollowTheSelectionUntilClosed()
    {
        await OpenCompetitionAsync(TestEnvironment.Instance.SyntheticId);
        await _app.OnUiAsync(() => _app.Vm.OpenFinishReadCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<FinishReadViewModel>(Shell().SelectedPage);
        await _app.WaitUntilAsync(() => page.Readouts.Count > 2, what: "read-outs listed");
        await _app.OnUiAsync(() => page.SelectedReadout = null);
        var table = await _app.OnUiAsync(() =>
            _app.Window.GetVisualDescendants().OfType<SheetTable>().Single(t => t.Name == "Sheet"));
        await _app.WaitUntilAsync(() => table.VisibleItems.Count > 2, what: "the log shows the rows");
        await _app.SettleAsync();
        var first = (FinishReadRowViewModel)table.VisibleItems[0]!;
        var second = (FinishReadRowViewModel)table.VisibleItems[1]!;

        await ClickAsync(table, second);
        await _app.WaitUntilAsync(() => ReferenceEquals(page.SelectedReadout, second), what: "row selected");
        await _app.SettleAsync();
        Assert.False(page.Splits.HasData);

        await Task.Delay(700);      // not a double click with the one above
        await ClickAsync(table, first);
        await ClickAsync(table, first);
        await _app.WaitUntilAsync(() => page.Splits.HasData, what: "splits open");
        Assert.Contains(first.ChipNumber, page.Splits.Heading);

        await _app.OnUiAsync(() => page.SelectedReadout = second);
        await _app.WaitUntilAsync(() => page.Splits.Heading.Contains(second.ChipNumber), what: "splits follow the selection");

        await _app.OnUiAsync(() => page.Splits.CloseCommand.Execute(null));
        await _app.OnUiAsync(() => page.SelectedReadout = first);
        await _app.SettleAsync();
        Assert.False(page.Splits.HasData);
        // A reload (every new read-out does one) does not bring a closed panel back.
        await _app.OnUiAsync(() => page.LoadAsync());
        await _app.SettleAsync();
        Assert.False(page.Splits.HasData);
        AssertNoUiErrors();
    }

    [Fact]
    public async Task ChipReturnFoldsItsReadingSettings()
    {
        await OpenCompetitionAsync(TestEnvironment.Instance.SyntheticId);
        await _app.OnUiAsync(() => _app.Vm.OpenChipsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        await _app.OnUiAsync(() => ((ChipsViewModel)Shell().SelectedPage!).OpenReturnCommand.Execute(null));
        await _app.WaitUntilAsync(() => Shell().SelectedPage is ChipReturnViewModel, what: "chip return shown");
        await _app.SettleAsync();
        var page = (ChipReturnViewModel)Shell().SelectedPage!;
        try
        {
            Assert.True(page.IsReadingExpanded);
            Assert.True(await VisibleAsync("FileBox"));
            await _app.OnUiAsync(() => page.ToggleReadingCommand.Execute(null));
            await _app.SettleAsync();
            Assert.False(await VisibleAsync("FileBox"));
            Assert.True(await VisibleAsync("StartButton"));

            await _app.OnUiAsync(() => page.IsReadingExpanded = true);
            await _app.OnUiAsync(() => page.StartStopReadingCommand.Execute(null));
            await _app.SettleAsync();
            Assert.True(page.ReadingEnabled);
            Assert.True(page.ShowReadingSummary);
            Assert.Contains("return.csv", page.ReadingSummary);
            Assert.True(await VisibleAsync("StartButton"));
        }
        finally
        {
            await _app.OnUiAsync(() =>
            {
                page.ReadingEnabled = false;
                page.IsReadingExpanded = true;
            });
            await _app.SettleAsync();
        }
        AssertNoUiErrors();
    }

    [Fact]
    public async Task GroupsCourseEditorStartsLow()
    {
        await OpenCompetitionAsync(TestEnvironment.Instance.SyntheticId);
        await _app.OnUiAsync(() => _app.Vm.OpenGroupsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = (GroupsViewModel)Shell().SelectedPage!;
        await _app.OnUiAsync(() => page.SelectedGroup = page.Groups[0]);
        await _app.SettleAsync();
        var height = await _app.OnUiAsync(() =>
            _app.Window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "EditorGrid").RowDefinitions[2].ActualHeight);
        var detailed = page.IsRelayEditorVisible || page.IsScatterEditorVisible || page.IsPatternPreviewVisible;
        Assert.False(detailed);
        Assert.Equal(104, height, 1);
        AssertNoUiErrors();
    }

    private Task<bool> VisibleAsync(string name) => _app.OnUiAsync(() =>
        _app.Window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible));

    private Task<string?> AddCaptionAsync() => _app.OnUiAsync(() =>
        _app.Window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && ReferenceEquals(b.Command, ((GroupsViewModel)Shell().SelectedPage!).AddGroupCommand))
            .GetVisualDescendants().OfType<ShortLabel>().Single().Text);

    private Task<Size> CardSizeAsync<TView>() where TView : UserControl => _app.OnUiAsync(() =>
        ((Control)_app.Window.GetVisualDescendants().OfType<TView>().Single().Content!).Bounds.Size);

    private async Task ResizeAsync(double width, double height)
    {
        await _app.OnUiAsync(() => { _app.Window.Width = width; _app.Window.Height = height; });
        await _app.SettleAsync();
    }

    private async Task ClickAsync(SheetTable table, object row)
    {
        var point = await _app.OnUiAsync(() => CellCenter(table, row));
        await _app.OnUiAsync(() => _app.Window.MouseDown(point, MouseButton.Left));
        await _app.OnUiAsync(() => _app.Window.MouseUp(point, MouseButton.Left));
    }

    // The window-space centre of a realised cell of the given row (the first one found).
    private static Point CellCenter(SheetTable table, object row)
    {
        foreach (var d in table.GetVisualDescendants())
        {
            if (d.GetType().Name != "SheetCell" || d is not Control cell || !ReferenceEquals(cell.DataContext, row)
                || cell.Bounds.Width <= 0)
                continue;
            var centre = new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2);
            return cell.TranslatePoint(centre, TopLevel.GetTopLevel(table)!) ?? throw new InvalidOperationException("cell not in the tree");
        }
        throw new InvalidOperationException("no realised cell for the row");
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
