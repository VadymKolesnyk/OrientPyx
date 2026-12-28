using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.Views.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>A dialog wider than a small window is narrowed to it (<see cref="DialogHost"/>), not cut on both sides.</summary>
[Collection(AppCollection.Name)]
public sealed class DialogFitTests
{
    private readonly HeadlessApp _app;

    public DialogFitTests(HeadlessApp app) => _app = app;

    [Fact]
    public async Task WideDialogsFitTheSmallestWindow()
    {
        await _app.SettleAsync();
        var (width, height) = await _app.OnUiAsync(() => (_app.Window.Width, _app.Window.Height));
        try
        {
            await _app.OnUiAsync(() => { _app.Window.Width = 1200; _app.Window.Height = 800; });
            await _app.OnUiAsync(() => Dialogs.Current = CreateSplit());
            await _app.SettleAsync();
            Assert.Equal(900, await _app.OnUiAsync(() => Card<SplitGroupsView>().Bounds.Width));

            await _app.OnUiAsync(() => { _app.Window.Width = _app.Window.MinWidth; _app.Window.Height = 640; });
            await _app.SettleAsync();
            await _app.ScreenshotAsync("dialog-fit-split");
            await _app.OnUiAsync(AssertInside<SplitGroupsView>);

            // Growing the window gives the dialog its own width back.
            await _app.OnUiAsync(() => { _app.Window.Width = 1200; });
            await _app.SettleAsync();
            Assert.Equal(900, await _app.OnUiAsync(() => Card<SplitGroupsView>().Bounds.Width));

            // Opened on a window that is already small.
            await _app.OnUiAsync(() => { Dialogs.Current = null; _app.Window.Width = _app.Window.MinWidth; });
            await _app.SettleAsync();
            await _app.OnUiAsync(() => Dialogs.Current = CreateSplit());
            await _app.SettleAsync();
            await _app.OnUiAsync(AssertInside<SplitGroupsView>);

            // A dialog whose MinWidth (not Width) is wider than the window.
            await _app.OnUiAsync(() => Dialogs.Current = new CsvMappingViewModel(
                TestEnvironment.Instance.Services.GetRequiredService<ILocalizationService>(),
                new CsvParser().Parse("Коваль Олег;1990;Ч21;8002000\nБондар Ірина;1995;Ж21;8002001\n")));
            await _app.SettleAsync();
            await _app.ScreenshotAsync("dialog-fit-csv");
            await _app.OnUiAsync(AssertInside<CsvMappingView>);
        }
        finally
        {
            await _app.OnUiAsync(() =>
            {
                Dialogs.Current = null;
                _app.Window.Width = width;
                _app.Window.Height = height;
            });
            await _app.SettleAsync();
        }
    }

    /// <summary>The interface size stays as chosen in a small window; the content keeps its least room and scrolls.</summary>
    [Fact]
    public async Task LargeScaleIsKeptAndTheContentScrolls()
    {
        await _app.SettleAsync();
        var scale = _app.Vm.UiScale;
        var (width, height) = await _app.OnUiAsync(() => (_app.Window.Width, _app.Window.Height));
        try
        {
            await _app.OnUiAsync(() => { _app.Window.Width = 1520; _app.Window.Height = 960; });
            await _app.OnUiAsync(() => scale.SetScaleAsync(1.6));
            await _app.SettleAsync();
            Assert.Equal((false, false), await _app.OnUiAsync(Scrolls));

            await _app.OnUiAsync(() => { _app.Window.Width = _app.Window.MinWidth; _app.Window.Height = _app.Window.MinHeight; });
            await _app.SettleAsync();
            Assert.Equal(1.6, scale.Scale, 3);
            Assert.Equal((true, true), await _app.OnUiAsync(Scrolls));

            await _app.OnUiAsync(() => { _app.Window.Width = 1520; _app.Window.Height = 960; });
            await _app.SettleAsync();
            Assert.Equal((false, false), await _app.OnUiAsync(Scrolls));
        }
        finally
        {
            await _app.OnUiAsync(() => scale.SetScaleAsync(1.0));
            await _app.OnUiAsync(() => { _app.Window.Width = width; _app.Window.Height = height; });
            await _app.SettleAsync();
        }
    }

    private (bool Across, bool Down) Scrolls()
    {
        var room = _app.Window.GetVisualDescendants().OfType<RoomScroll>().First();
        return (room.Extent.Width > room.Viewport.Width + 0.5, room.Extent.Height > room.Viewport.Height + 0.5);
    }

    private DialogService Dialogs => (DialogService)_app.Vm.Dialogs;

    private static SplitGroupsViewModel CreateSplit()
    {
        var services = TestEnvironment.Instance.Services;
        var data = new IofCourseData
        {
            Courses = new[] { "Ч21", "ЧЖ16", "Ч12", "Ч14Ж14" }.Select(n => new IofCourse { Name = n, ControlCodes = ["31"] }).ToList(),
        };
        return new SplitGroupsViewModel(
            services.GetRequiredService<ILocalizationService>(), services.GetRequiredService<ICourseNameSplitter>(), data);
    }

    private Border Card<TView>() where TView : UserControl =>
        (Border)_app.Window.GetVisualDescendants().OfType<TView>().Single().Content!;

    private void AssertInside<TView>() where TView : UserControl
    {
        var card = Card<TView>();
        var host = card.FindAncestorOfType<DialogHost>()!;
        foreach (var control in card.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Append<Control>(card))
        {
            var left = control.TranslatePoint(default, host)!.Value.X;
            var right = control.TranslatePoint(new Point(control.Bounds.Width, 0), host)!.Value.X;
            Assert.True(left >= -0.5 && right <= host.Bounds.Width + 0.5, $"{control} is cut: {left}…{right} of {host.Bounds.Width}");
        }
    }
}
