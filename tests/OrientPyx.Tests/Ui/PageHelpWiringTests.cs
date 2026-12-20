using System.Reflection;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// Every page the main window holds opens its «?» help: the window subscribes to the page's <c>HelpRequested</c> and
/// <c>BlockHelpRequested</c> in one hand-kept list, and a page left out of it showed nothing on a click (auto-export,
/// backups, a plugin report). About has no header «?».
/// </summary>
[Collection(AppCollection.Name)]
public sealed class PageHelpWiringTests
{
    private readonly HeadlessApp _app;

    public PageHelpWiringTests(HeadlessApp app) => _app = app;

    [Fact]
    public async Task EveryPageOfTheWindowOpensItsHelp()
    {
        var window = _app.Vm;
        var pages = await _app.OnUiAsync(() => typeof(MainWindowViewModel)
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(f => f.GetValue(window))
            .OfType<PageViewModelBase>()
            .Where(p => p is not AboutViewModel)
            .Distinct()
            .ToList());
        Assert.Contains(pages, p => p is AutoExportViewModel);

        var unwired = pages
            .Where(p => !Subscribed(p, nameof(PageViewModelBase.HelpRequested), window)
                        || !Subscribed(p, nameof(PageViewModelBase.BlockHelpRequested), window))
            .Select(p => p.GetType().Name)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(unwired.Count == 0, "Pages whose «?» opens nothing: " + string.Join(", ", unwired));
    }

    // A field-like event keeps its handlers in a private field of the same name.
    private static bool Subscribed(PageViewModelBase page, string eventName, object window) =>
        typeof(PageViewModelBase).GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(page)
            is Delegate handlers && handlers.GetInvocationList().Any(d => ReferenceEquals(d.Target, window));
}
