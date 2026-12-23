using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.DataAccess.Network;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Presentation.Views.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// «Онлайн-результати» through the real window: four tabs («Сайт OrientPyx», «MOP (MeOS Protocol)», «API для табло», «Автоекспорт»); MOP started against
/// a local fake MOP server (headers, «Онлайн MOP» in the top bar, the status line) and stopped; the API switched on for
/// this computer only, answering a request that the tab then lists, and off again; the Settings page no longer holds the
/// Supabase connection.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class OnlineResultsTabsUiTests
{
    private readonly HeadlessApp _app;

    public OnlineResultsTabsUiTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    private sealed record MopPost(string Competition, string Password, string ContentType, long Length);

    [Fact]
    public async Task FourTabs_MopSendsToALocalServer_ApiServesWhileOn()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_online_tabs"), name: "Онлайн вкладки");
        await c.AddControlsAsync(1, "S1", "31", "32", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 F1");
        await c.AddRunnerAsync("Бігун А", "1", "801", "Ч21", CompetitionBuilder.At(10, 0));
        await c.AddReadoutAsync(1, "801", "31 32", CompetitionBuilder.At(10, 0), CompetitionBuilder.At(10, 25));
        await OpenCompetitionAsync(c.Summary.Identifier);
        var loc = _app.Vm.Localization;

        await _app.OnUiAsync(() => _app.Vm.OpenOnlineResultsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<OnlineResultsViewModel>(Shell().SelectedPage);

        // The header is the page's name; the competition's name goes to the site's «Назва» field.
        Assert.Equal(loc.Get("Page.OnlineResults.Title"), page.Title);
        Assert.Equal("Онлайн вкладки", page.SiteTitle);
        Assert.Contains(loc.Get("Page.OnlineResults.Title"), await _app.OnUiAsync(ShownTexts));

        // ---- the four tabs
        var headers = await _app.OnUiAsync(() => Tabs().Items.OfType<TabItem>()
            .Select(t => (t.Header as TextBlock)?.Text).ToList());
        Assert.Equal([loc.Get("OnlineResults.Tab.Site"), loc.Get("OnlineResults.Tab.Mop"), loc.Get("OnlineResults.Tab.Api"),
            loc.Get("OnlineResults.Tab.AutoExport")], headers);
        (int Index, string Key)[] marks =
        [
            (OnlineResultsViewModel.SiteTab, "OnlineResults.Connection.Title"),
            (OnlineResultsViewModel.MopTab, "Mop.Competition.Title"),
            (OnlineResultsViewModel.ApiTab, "OnlineResults.Api.Title"),
            (OnlineResultsViewModel.AutoExportTab, "AutoExport.Settings.Title"),
        ];
        foreach (var (index, key) in marks)
        {
            await _app.OnUiAsync(() => page.SelectedTabIndex = index);
            await _app.SettleAsync();
            Assert.Equal(index, await _app.OnUiAsync(() => Tabs().SelectedIndex));
            Assert.True(await _app.OnUiAsync(() => ShownTexts().Contains(loc.Get(key))), $"tab {index} shows «{loc.Get(key)}»");
            await _app.ScreenshotAsync($"online-tab-{index}");
        }

        // ---- MOP against a local server («Свій сервер»)
        var posts = new ConcurrentQueue<MopPost>();
        var (server, port) = await LocalPortBinder.StartAsync(p => FakeMopServer(p, posts), 0, 1, CancellationToken.None);
        var mop = page.Mop;
        await using (server)
        {
            await _app.OnUiAsync(() =>
            {
                page.SelectedTabIndex = OnlineResultsViewModel.MopTab;
                Assert.Equal(MopServer.Custom, mop.ServerOptions[0].Server); // «Свій сервер» first
                mop.SelectedServer = mop.ServerOptions.Single(o => o.Server == MopServer.Custom);
                mop.Url = $"http://127.0.0.1:{port}/mop";
                mop.CompetitionId = "4711";
                mop.Password = "pw";
            });
            await _app.OnUiAsync(() => mop.StartCommand.ExecuteAsync(null));
            try
            {
                Assert.True(mop.IsRunning, string.Join(Environment.NewLine, mop.LogLines));
                await _app.WaitUntilAsync(() => !posts.IsEmpty, what: "the fake MOP server got a document");
                var first = posts.First();
                Assert.Equal(("4711", "pw"), (first.Competition, first.Password));
                Assert.True(first.Length > 0);
                var sent = string.Format(loc.Get("Mop.Status.Sent"), 1, 0, "@").Split(';')[0];
                await _app.WaitUntilAsync(() => mop.StatusText.Contains(sent), what: "the status line counts the runner");
                var activity = await _app.OnUiAsync(() =>
                    _app.Vm.Activities.Activities.SingleOrDefault(a => a.Title == loc.Get("Activity.Mop.Title")));
                Assert.NotNull(activity);
                await _app.SettleAsync();
                await _app.ScreenshotAsync("online-mop-running");
            }
            finally
            {
                await _app.OnUiAsync(() => mop.StopCommand.Execute(null));
            }
            Assert.False(mop.IsRunning);
            Assert.Equal(loc.Get("Mop.Status.Stopped"), mop.StatusText);
            Assert.DoesNotContain(await _app.OnUiAsync(() => _app.Vm.Activities.Activities.ToList()),
                a => a.Title == loc.Get("Activity.Mop.Title"));
            Assert.Contains(mop.LogLines, l => l.Contains("4711"));
            await server.StopAsync();
        }
        await _app.OnUiAsync(() => mop.SelectedServer = mop.ServerOptions.Single(o => o.Server == MopServer.OResults));

        // ---- the API, this computer only (no firewall prompt), on a free port
        var api = page.Api;
        var apiPort = FreePort();
        await _app.OnUiAsync(() =>
        {
            page.SelectedTabIndex = OnlineResultsViewModel.ApiTab;
            api.PortText = apiPort.ToString();
            api.LocalOnly = true;
            api.Password = string.Empty;
        });
        Assert.False(api.ShowNoPasswordWarning, "no warning when only this computer can connect");
        await _app.OnUiAsync(() => api.Enabled = true);
        try
        {
            await _app.WaitUntilAsync(() => api.IsRunning && !api.IsApplying, what: "the API serves");
            var url = $"http://127.0.0.1:{apiPort}/meos";
            Assert.Contains(api.Links, l => l.Url == url);
            Assert.Contains(api.Links, l => l.Url == url + "?get=iofresult");
            using (var http = new HttpClient())
            {
                var answer = await http.GetAsync(url + "?get=status");
                Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            }
            await _app.WaitUntilAsync(() => api.RequestsText.Contains("get=status"), what: "the request is listed");
            var apiActivity = await _app.OnUiAsync(() =>
                _app.Vm.Activities.Activities.SingleOrDefault(a => a.Title == loc.Get("Activity.MeosApi.Title")));
            Assert.NotNull(apiActivity);
            Assert.False(apiActivity.CanPause);
            await _app.SettleAsync();
            await _app.ScreenshotAsync("online-api-running");

            // LAN without a password warns.
            await _app.OnUiAsync(() => api.LanAccess = true);
            Assert.True(api.ShowNoPasswordWarning);
            Assert.True(api.IsDirty);
            await _app.OnUiAsync(() => api.LocalOnly = true);
            Assert.False(api.IsDirty);
        }
        finally
        {
            await _app.OnUiAsync(() => api.Enabled = false);
            await _app.WaitUntilAsync(() => api.State == MeosApiControllerState.Off && !api.IsApplying, what: "the API is off again");
        }
        Assert.Empty(api.Links);
        await _app.WaitUntilAsync(() => _app.Vm.Activities.Activities.All(a => a.Title != loc.Get("Activity.MeosApi.Title")),
            what: "the API activity is gone");
        AssertNoUiErrors();
    }

    /// <summary>A competition whose identifier is all Cyrillic has a blank slug: publishing must not start under it.</summary>
    [Fact]
    public async Task PublishingDoesNotStart_WithoutASlug()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_online_noslug"));
        await OpenCompetitionAsync(c.Summary.Identifier);
        var settings = (IAppSettingsService)typeof(OnlineResultsViewModel)
            .GetField("_appSettings", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(await OpenPageAsync())!;
        var before = await settings.GetOnlineApiSettingsAsync();
        await settings.SaveOnlineApiSettingsAsync(new OnlineApiSettings("http://127.0.0.1:1", "key", string.Empty, 10));
        try
        {
            var page = await OpenPageAsync();
            await _app.OnUiAsync(() => page.Slug = "  ");
            await _app.OnUiAsync(() => page.StartPublishingCommand.ExecuteAsync(null));
            await _app.SettleAsync();
            Assert.False(page.IsPublishing);
            Assert.Contains(page.LogLines, l => l.Contains(_app.Vm.Localization.Get("OnlineResults.Log.NoSlug")));
        }
        finally
        {
            await settings.SaveOnlineApiSettingsAsync(before);
        }
        AssertNoUiErrors();
    }

    private async Task<OnlineResultsViewModel> OpenPageAsync()
    {
        await _app.OnUiAsync(() => _app.Vm.OpenOnlineResultsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        return Assert.IsType<OnlineResultsViewModel>(Shell().SelectedPage);
    }

    [Fact]
    public async Task SettingsPage_NoLongerHoldsTheOnlineConnection()
    {
        await _app.SettleAsync();
        var loc = _app.Vm.Localization;
        await _app.OnUiAsync(() => _app.Vm.OpenSettingsCommand.Execute(null));
        await _app.SettleAsync();
        try
        {
            var texts = await _app.OnUiAsync(() => _app.Window.GetVisualDescendants().OfType<SettingsView>().Single()
                .GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList());
            Assert.NotEmpty(texts);
            Assert.DoesNotContain(loc.Get("OnlineResults.Connection.SupabaseUrl"), texts);
            Assert.DoesNotContain(loc.Get("OnlineResults.Connection.ServiceKey"), texts);
            Assert.DoesNotContain(typeof(SettingsViewModel).GetProperties(), p => p.Name.StartsWith("Online", StringComparison.Ordinal));
        }
        finally
        {
            await _app.OnUiAsync(() => _app.Vm.CloseSettingsCommand.Execute(null));
            await _app.SettleAsync();
        }
        AssertNoUiErrors();
    }

    // A MOP server that takes every document: records the headers and answers OK.
    private static WebApplication FakeMopServer(int port, ConcurrentQueue<MopPost> posts)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        var app = builder.Build();
        app.Run(async http =>
        {
            using var body = new MemoryStream();
            await http.Request.Body.CopyToAsync(body);
            posts.Enqueue(new MopPost(http.Request.Headers["competition"].ToString(), http.Request.Headers["pwd"].ToString(),
                http.Request.ContentType ?? string.Empty, body.Length));
            http.Response.ContentType = "text/xml";
            await http.Response.WriteAsync("<?xml version=\"1.0\"?><MOPStatus status=\"OK\"></MOPStatus>");
        });
        return app;
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private OnlineResultsView View() => _app.Window.GetVisualDescendants().OfType<OnlineResultsView>().Single();

    private TabControl Tabs() => View().GetVisualDescendants().OfType<TabControl>().First();

    // The texts of the selected tab (and the page header).
    private HashSet<string> ShownTexts() =>
        View().GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty).ToHashSet();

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
