using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.Views.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>«Аналіз старту»: the rows and groups with neighbours sharing the chosen field are highlighted, and a drag
/// compares them again.</summary>
[Collection(AppCollection.Name)]
public sealed class StartOrderUiTests
{
    private readonly HeadlessApp _app;

    public StartOrderUiTests(HeadlessApp app) => _app = app;

    [Fact]
    public async Task NeighboursAreHighlightedAndFollowTheOrder()
    {
        await _app.SettleAsync();
        var services = TestEnvironment.Instance.Services;
        var preferences = new UiPreferencesService();
        var remembered = preferences.StartAnalysisField;
        var dialogs = (DialogService)_app.Vm.Dialogs;
        var (width, height) = await _app.OnUiAsync(() => (_app.Window.Width, _app.Window.Height));
        try
        {
            preferences.StartAnalysisField = StartNeighbourField.Club;
            var vm = await _app.OnUiAsync(() =>
            {
                _app.Window.Width = 1200;
                _app.Window.Height = 760;
                var dialog = new StartOrderViewModel(services.GetRequiredService<ILocalizationService>(), Data(), preferences);
                dialogs.Current = dialog;
                return dialog;
            });
            await _app.SettleAsync();

            // Ч21 by club: Компас, Компас, Азимут, Азимут, Компас — two separate runs.
            Assert.Equal(StartNeighbourField.Club, vm.SelectedField.Value);
            Assert.Equal([2, 0, 0], vm.Groups.Select(g => g.MatchCount));
            Assert.Equal([false, true, false, true, false], vm.Members.Select(m => m.MatchesPrevious));
            Assert.Equal([true, true, true, true, false], await _app.OnUiAsync(TintedRows));
            Assert.True(vm.HasMatches);
            await _app.ScreenshotAsync("start-analysis-club");

            // The last «Компас» between the two «Азимут» splits them; the first pair stays.
            await _app.OnUiAsync(() => vm.MoveTo(vm.Members[4], 3));
            await _app.SettleAsync();
            Assert.Equal([1, 0, 0], vm.Groups.Select(g => g.MatchCount));
            Assert.Equal([true, true, false, false, false], await _app.OnUiAsync(TintedRows));

            // The second «Компас» goes last: nobody is left, the group is no longer amber.
            await _app.OnUiAsync(() => vm.MoveTo(vm.Members[1], 5));
            await _app.SettleAsync();
            Assert.False(vm.HasMatches);
            Assert.True(vm.IsClean);
            Assert.DoesNotContain(true, await _app.OnUiAsync(TintedRows));
            await _app.ScreenshotAsync("start-analysis-clean");

            // Another field is compared over the order on screen and remembered.
            await _app.OnUiAsync(() => vm.SelectedField = vm.FieldOptions.First(o => o.Value == StartNeighbourField.Region));
            await _app.SettleAsync();
            Assert.Equal(StartNeighbourField.Region, new UiPreferencesService().StartAnalysisField);
            Assert.Equal(1, vm.Groups[1].MatchCount);
            Assert.True(vm.Groups[1].HasMatches);

            // Nobody has a ДЮСШ: said so, not «nobody starts one after the other».
            await _app.OnUiAsync(() => vm.SelectedField = vm.FieldOptions.First(o => o.Value == StartNeighbourField.Dussh));
            Assert.False(vm.IsClean);
            Assert.False(vm.HasMatches);
            Assert.NotEmpty(vm.Summary);

            await _app.OnUiAsync(() => vm.SelectedField = vm.FieldOptions.First(o => o.Value == StartNeighbourField.None));
            await _app.SettleAsync();
            Assert.False(vm.HasSummary);
            Assert.All(vm.Groups, g => Assert.False(g.HasMatches));

            // The smallest window.
            await _app.OnUiAsync(() =>
            {
                vm.SelectedField = vm.FieldOptions.First(o => o.Value == StartNeighbourField.Region);
                vm.SelectedGroup = vm.Groups[1];
                _app.Window.Width = _app.Window.MinWidth;
                _app.Window.Height = _app.Window.MinHeight;
            });
            await _app.SettleAsync();
            await _app.ScreenshotAsync("start-analysis-small");
        }
        finally
        {
            preferences.StartAnalysisField = remembered;
            await _app.OnUiAsync(() =>
            {
                dialogs.Current = null;
                _app.Window.Width = width;
                _app.Window.Height = height;
            });
            await _app.SettleAsync();
        }
    }

    private List<bool> TintedRows() => _app.Window.GetVisualDescendants().OfType<StartOrderView>().Single()
        .GetVisualDescendants().OfType<Border>().Where(b => b.Name == "MemberRow")
        .Select(b => b.Background is ISolidColorBrush { Color.A: > 0 }).ToList();

    private static StartOrderData Data() => new(
    [
        Group("Ч21", ("Коваль Олег", "Київська", "Компас"), ("Бондар Іван", "Львівська", "Компас"), ("Мельник Петро", "Київська", "Азимут"),
            ("Шевченко Тарас", "Одеська", "Азимут"), ("Ткаченко Юрій", "Харківська", "Компас")),
        Group("Ж21", ("Кравець Ірина", "Львівська", "Компас"), ("Мороз Олена", "Львівська", "Азимут"), ("Лисенко Анна", "Київська", "")),
        Group("Ч16", ("Савчук Марко", "Одеська", "")),
    ]);

    private static StartOrderGroup Group(string name, params (string Name, string Region, string Club)[] members) => new(
        Guid.NewGuid(), name,
        members.Select((m, i) => new StartOrderMember(Guid.NewGuid(), new TimeSpan(11, i, 0), $"{100 + i}", m.Name, m.Region, m.Club, "")).ToList());
}
