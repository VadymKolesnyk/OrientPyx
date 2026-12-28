using Avalonia.Controls;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>The «?» in a dialog's header opens the help over the dialog, and the dialog comes back with what was chosen in it.</summary>
[Collection(AppCollection.Name)]
public sealed class DialogHelpTests
{
    private readonly HeadlessApp _app;

    public DialogHelpTests(HeadlessApp app) => _app = app;

    private static ILocalizationService Loc => TestEnvironment.Instance.Services.GetRequiredService<ILocalizationService>();

    [Fact]
    public async Task StartAnalysisKeepsItsFieldAndGroup()
    {
        var preferences = new UiPreferencesService();
        var remembered = preferences.StartAnalysisField;
        try
        {
            static StartOrderGroup Group(string name) => new(Guid.NewGuid(), name,
                [.. new[] { "Коваль Олег", "Бондар Іван" }.Select((n, i) =>
                    new StartOrderMember(Guid.NewGuid(), new TimeSpan(11, i, 0), $"{i + 1}", n, "Київська", "Компас", ""))]);
            await OpenAndCloseHelpAsync("Help.Participants.StartOrder", "start",
                () =>
                {
                    var vm = new StartOrderViewModel(Loc, new StartOrderData([Group("Ч21"), Group("Ж21")]), preferences);
                    vm.SelectedField = vm.FieldOptions.First(o => o.Value == StartNeighbourField.Region);
                    vm.SelectedGroup = vm.Groups[1];
                    vm.MoveTo(vm.Members[0], 2);
                    return vm;
                },
                vm =>
                {
                    Assert.Equal(StartNeighbourField.Region, vm.SelectedField.Value);
                    Assert.Same(vm.Groups[1], vm.SelectedGroup);
                    Assert.Equal(["Бондар Іван", "Коваль Олег"], vm.Members.Select(m => m.Member.FullName));
                });
        }
        finally
        {
            preferences.StartAnalysisField = remembered;
        }
    }

    [Fact]
    public Task NeutralLegsKeepTheirGroupAndTicks()
    {
        static CourseLeg L(string from, string to) => new(from, to, null, null, []);
        return OpenAndCloseHelpAsync("Help.FinishRead.NeutralLegs", "neutral-legs",
            () =>
            {
                var vm = new NeutralLegsViewModel(Loc,
                [
                    new NeutralLegsGroup(Guid.NewGuid(), "A", true, [L("31", "32")], []),
                    new NeutralLegsGroup(Guid.NewGuid(), "B", true, [L("31", "32")], []),
                ]);
                vm.SelectedGroup = vm.Groups[1];
                vm.Groups[1].Legs[0].IsRemoved = true;
                vm.Groups[1].Legs[0].LimitText = "1:00";
                return vm;
            },
            vm =>
            {
                Assert.Same(vm.Groups[1], vm.SelectedGroup);
                Assert.True(vm.Groups[1].Legs[0].IsRemoved);
                Assert.Equal("1:00", vm.Groups[1].Legs[0].LimitText);
            });
    }

    [Fact]
    public Task ClockOffsetsKeepTheTypedText() => OpenAndCloseHelpAsync("Help.FinishRead.ClockOffsets", "clock-offsets",
        () =>
        {
            var vm = new ClockOffsetsViewModel(Loc, new ClockOffsets(TimeSpan.Zero, TimeSpan.Zero, new Dictionary<string, TimeSpan>()), [new ControlPoint { Code = "31" }]);
            vm.Start.Text = "+1:00:00";
            return vm;
        },
        vm => Assert.Equal("+1:00:00", vm.Start.Text));

    [Fact]
    public Task ChipScanKeepsItsFieldAndChips()
    {
        var field = new CustomField("chip-type", "Тип чіпа", CustomFieldKind.Choice, [new ChoiceOption("AIR")], CustomField.UserSource, 0);
        return OpenAndCloseHelpAsync("Help.Participants.ChipScan", "chip-scan",
            () =>
            {
                var vm = new ChipScanViewModel(Loc, 
                    [.. new[] { "Коваль Олег", "Бондар Іван" }.Select((n, i) =>
                        new ChipScanCandidate(Guid.NewGuid(), $"{i + 1}", n, "Ч21", new Dictionary<string, string> { ["chip-type"] = "AIR" }, Row: n))], [field], [],
                    new Dictionary<string, string>(TextKey.Comparer), new ChipScanSettings { FieldKey = field.Key },
                    Path.Combine(Path.GetTempPath(), "rentchip.csv"), new NoLayoutStore());
                vm.HandleScan("9007400");
                return vm;
            },
            vm =>
            {
                Assert.Equal(field.Key, vm.SelectedField.Key);
                Assert.Equal("9007400", vm.Rows[0].Chip);
                Assert.NotNull(vm.Rows[1].SelectedRule);
            });
    }

    private sealed class NoLayoutStore : ITableLayoutStore
    {
        public string? CurrentScopeId => null;
        public TableLayout? Load(string tableKey) => null;
        public void Save(string tableKey, TableLayout layout) { }
        public void SaveDefault(string tableKey, TableLayout layout) { }
        public void ClearLayout(string tableKey) { }
        public bool HasDefault(string tableKey) => false;
    }

    private async Task OpenAndCloseHelpAsync<TDialog>(string prefix, string shot, Func<TDialog> create, Action<TDialog> check)
        where TDialog : ObservableObject
    {
        await _app.SettleAsync();
        var dialogs = (DialogService)_app.Vm.Dialogs;
        try
        {
            var dialog = await _app.OnUiAsync(create);
            await _app.OnUiAsync(() => dialogs.Current = dialog);
            await _app.SettleAsync();
            await _app.ScreenshotAsync($"dialog-help-{shot}");

            await _app.OnUiAsync(() =>
            {
                var button = _app.Window.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Classes.Contains("help") && Equals(b.CommandParameter, prefix));
                Assert.True(button.IsEffectivelyVisible);
                button.Command!.Execute(button.CommandParameter);
            });
            await _app.SettleAsync();
            var help = Assert.IsType<ScreenHelpViewModel>(dialogs.Current);
            Assert.Equal(prefix, help.KeyPrefix);
            await _app.ScreenshotAsync($"dialog-help-{shot}-open");

            await _app.OnUiAsync(() => help.CloseCommand.Execute(null));
            await _app.SettleAsync();
            Assert.Same(dialog, dialogs.Current);
            await _app.OnUiAsync(() => check(dialog));
        }
        finally
        {
            await _app.OnUiAsync(() => dialogs.Current = null);
            await _app.SettleAsync();
        }
    }
}
