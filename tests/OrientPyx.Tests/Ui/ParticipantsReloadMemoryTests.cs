using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// The participants page reloads itself on every change another machine makes (a host reloads it for each write of
/// its stations). Those live reloads must not keep memory: on the host of a real competition the process grew to
/// several GB over an hour of «Мандатка» marks from a station.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ParticipantsReloadMemoryTests
{
    private const int Runners = 400;
    private const int Reloads = 40;
    private const int Window = 10;

    private static readonly MethodInfo ReloadMethod =
        typeof(PageViewModelBase).GetMethod("ReloadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly HeadlessApp _app;
    private readonly ITestOutputHelper _output;

    public ParticipantsReloadMemoryTests(HeadlessApp app, ITestOutputHelper output)
    {
        _app = app;
        _output = output;
    }

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LiveReloads_DoNotKeepMemory(bool roster)
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next(roster ? "ui_memr" : "ui_memd"), dayCount: 2);
        for (var g = 0; g < 20; g++)
            await c.AddGroupAsync($"Ч{10 + g * 2}", "31-32-33");
        for (var i = 1; i <= Runners; i++)
            await c.AddRunnerAsync($"Бігун {i:000}", i.ToString(), (100000 + i).ToString(), $"Ч{10 + (i % 20) * 2}");
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenParticipantsCommand.ExecuteAsync(null));
        await _app.SettleAsync();
        var page = Assert.IsType<ParticipantsViewModel>(Shell().SelectedPage);
        var wanted = roster
            ? await _app.OnUiAsync(() => page.DayOptions.First(d => d.IsRoster))
            : await _app.OnUiAsync(() => page.DayOptions.First(d => !d.IsRoster));
        if (await _app.OnUiAsync(() => page.SelectedDay != wanted))
        {
            await _app.OnUiAsync(() => page.SelectedDay = wanted);
            await _app.SettleAsync();
        }
        await _app.WaitUntilAsync(() => roster ? page.Roster.Count == Runners : page.Participants.Count == Runners,
            TimeSpan.FromSeconds(60), "rows loaded");

        for (var i = 0; i < 3; i++)
            await ReloadAsync(page);

        // The heap after each reload. One sample swings by ±10 MB (pools and caches trimmed by a GC, the page's
        // pending work), more than 40 reloads keep, so a single before/after difference failed now and then without
        // any leak (on macOS at ~1 in 3 runs, base and branch alike). Garbage only adds, so the floor of each window
        // is what stays: a leak lifts the floor of the last window above the first one's.
        var samples = new List<long>();
        for (var i = 1; i <= Reloads; i++)
        {
            await ReloadAsync(page);
            samples.Add(Managed());
            if (i % 10 == 0)
                _output.WriteLine($"{(roster ? "roster" : "day grid")}: after {i} reloads {(samples[^1] - samples[0]) / 1024.0 / 1024.0:+0.0;-0.0} MB");
        }

        var first = samples.Take(Window).Min();
        var last = samples.TakeLast(Window).Min();
        var perReload = (last - first) / (double)(Reloads - Window);
        _output.WriteLine($"per reload: {perReload / 1024.0:0} KB");
        Assert.True(perReload < 200 * 1024, $"a live reload keeps {perReload / 1024.0:0} KB");
    }

    private async Task ReloadAsync(ParticipantsViewModel page)
    {
        await _app.OnUiAsync(() => (Task)ReloadMethod.Invoke(page, [CancellationToken.None])!);
        await _app.SettleAsync();
    }

    private static long Managed()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return GC.GetTotalMemory(forceFullCollection: true);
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
}
