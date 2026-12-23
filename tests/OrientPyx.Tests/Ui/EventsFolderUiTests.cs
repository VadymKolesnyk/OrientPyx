using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Presentation;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>The first start's folder window, the folder check in «Шляхи даних» and the «Файли .opyx» block.</summary>
[Collection(AppCollection.Name)]
public sealed class EventsFolderUiTests
{
    private readonly HeadlessApp _app;

    public EventsFolderUiTests(HeadlessApp app) => _app = app;

    private sealed class FakeChoice : IEventsFolderChoice
    {
        public string Suggested => Path.Combine(Path.GetTempPath(), "OrientPyxEvents");
        public Task<bool> IsNeededAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public EventsFolderProblem Check(string? path) =>
            path?.Contains("inside") == true ? EventsFolderProblem.InsideProgram : EventsFolderProblem.None;
    }

    private sealed class FakeArchives : IArchiveAssociation
    {
        public ArchiveAssociationStatus Status { get; set; } = new(ArchiveAssociationState.Other, "/other/app");
        public ArchiveAssociationStatus After { get; set; } = new(ArchiveAssociationState.ThisProgram, "/this/app");
        public Task<ArchiveAssociationStatus> CheckAsync() => Task.FromResult(Status);
        public Task<ArchiveAssociationStatus> AssociateAsync() => Task.FromResult(Status = After);
    }

    [Fact]
    public async Task FirstStartWindow_RefusesAFolderInsideTheProgram_ThenTakesTheSuggestedOne()
    {
        var choice = new FakeChoice();
        var loc = _app.Vm.Localization;
        EventsFolderWindow window = null!;
        await _app.OnUiAsync(() =>
        {
            window = new EventsFolderWindow(loc, choice);
            window.Show();
        });
        await _app.SettleAsync();
        await _app.OnUiAsync(() =>
        {
            Assert.Equal(choice.Suggested, window.FolderBox.Text);
            window.FolderBox.Text = "/inside";
        });
        await _app.SettleAsync();
        await _app.OnUiAsync(() => window.Confirm());
        await _app.SettleAsync();
        await _app.OnUiAsync(() =>
        {
            Assert.Null(window.ChosenPath);
            Assert.True(window.IsVisible);
            Assert.Equal(loc.Get("EventsFolder.Problem.InsideProgram"), window.ErrorText);
            window.FolderBox.Text = choice.Suggested;
            window.Confirm();
            Assert.Equal(Path.GetFullPath(choice.Suggested), window.ChosenPath);
            Assert.False(window.IsVisible);
        });
        Assert.Empty(_app.UiErrors);
    }

    [Fact]
    public async Task Settings_DoesNotSaveARefusedFolder()
    {
        var settings = TestEnvironment.Instance.Services.GetRequiredService<IAppSettingsService>();
        var before = (await settings.GetPathsAsync()).EventsPath;
        var vm = await CreateSettingsAsync(new FakeArchives());
        await _app.WaitUntilAsync(() => vm.EventsPath == before, what: "the stored path loaded");
        await _app.OnUiAsync(() =>
        {
            vm.EventsPath = "/inside";
            vm.SavePathsCommand.Execute(null);
        });
        await _app.WaitUntilAsync(() => vm.HasPathsProblem, what: "the folder refused");
        Assert.False(vm.PathsSaved);
        Assert.Equal(before, (await settings.GetPathsAsync()).EventsPath);

        await _app.OnUiAsync(() => vm.EventsPath = "/elsewhere");
        Assert.False(vm.HasPathsProblem);
    }

    [Fact]
    public async Task Archives_OtherProgram_CanBeLinked_AndARefusalIsExplained()
    {
        var archives = new FakeArchives();
        var vm = await CreateSettingsAsync(archives);
        await _app.OnUiAsync(() => vm.CheckArchivesCommand.ExecuteAsync(null));
        Assert.True(vm.CanLinkArchives);
        Assert.Contains("/other/app", vm.ArchivesText);

        archives.After = archives.Status;                       // the system keeps the user's earlier choice
        await _app.OnUiAsync(() => vm.LinkArchivesCommand.ExecuteAsync(null));
        Assert.True(vm.ArchivesLinkRefused);
        Assert.True(vm.CanLinkArchives);

        archives.After = new(ArchiveAssociationState.ThisProgram, "/this/app");
        await _app.OnUiAsync(() => vm.LinkArchivesCommand.ExecuteAsync(null));
        Assert.True(vm.ArchivesLinked);
        Assert.False(vm.ArchivesLinkRefused);
        Assert.False(vm.CanLinkArchives);
    }

    [Fact]
    public void AHandlerInsideTheProgramFolderIsThisProgram()
    {
        var install = Path.Combine(Path.GetTempPath(), "OrientPyx");
        Assert.Equal(ArchiveAssociationState.ThisProgram,
            ArchiveAssociation.Compare(Path.Combine(install, "current", "OrientPyx.exe"), install).State);
        Assert.Equal(ArchiveAssociationState.Other,
            ArchiveAssociation.Compare(Path.Combine(Path.GetTempPath(), "OrientPyx2", "OrientPyx.exe"), install).State);
        Assert.Equal(ArchiveAssociationState.None, ArchiveAssociation.Compare(null, install).State);
    }

    [Fact]
    public void ALaunchTakesTheArchivesOnlyWhenNoExistingProgramHasThem()
    {
        var root = Path.Combine(Path.GetTempPath(), "orientpyx-tests", "archives-" + Guid.NewGuid().ToString("N"));
        var install = Path.Combine(root, "OrientPyx");
        var otherCopy = Path.Combine(root, "Portable", "OrientPyx", "current", "OrientPyx.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(otherCopy)!);
        File.WriteAllText(otherCopy, "");
        try
        {
            Assert.True(ArchiveAssociation.ClaimsOnLaunch(null, install));                                              // nothing opens them
            Assert.True(ArchiveAssociation.ClaimsOnLaunch(Path.Combine(install, "current", "OrientPyx.exe"), install)); // this copy already
            Assert.True(ArchiveAssociation.ClaimsOnLaunch(Path.Combine(root, "Deleted", "OrientPyx.exe"), install));    // a copy that is gone
            Assert.False(ArchiveAssociation.ClaimsOnLaunch(otherCopy, install));                // another copy keeps them until the button
            Assert.False(ArchiveAssociation.ClaimsOnLaunch("notepad.exe", install));            // no folder to check: left alone
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MacHandlerQueryAnswers()
    {
        if (!OperatingSystem.IsMacOS())
            return;
        // Read only: whichever program is registered on this machine, or none.
        var handler = MacFileAssociation.CurrentHandler();
        Assert.True(handler is null || Path.IsPathFullyQualified(handler), handler);
    }

    private Task<SettingsViewModel> CreateSettingsAsync(IArchiveAssociation archives) => _app.OnUiAsync(() =>
    {
        var live = _app.Vm.Settings;
        T Field<T>(string name) => (T)typeof(SettingsViewModel)
            .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(live)!;
        return new SettingsViewModel(live.Localization, Field<IAppSettingsService>("_settings"), Field<IUiScaleService>("_uiScale"),
            Field<IBusyService>("_busy"), Field<IUpdateService>("_updates"), live.Mcp, Field<StationReadoutService>("_stationReadout"),
            new FakeChoice(), archives);
    });
}
