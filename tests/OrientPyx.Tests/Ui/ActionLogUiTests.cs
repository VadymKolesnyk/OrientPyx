using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;
using static OrientPyx.Tests.Support.CompetitionBuilder;

namespace OrientPyx.Tests.Ui;

/// <summary>«Довідка → Журнал дій» in the app: the menu command opens the page with the competition's changes, newest first.</summary>
[Collection(AppCollection.Name)]
public sealed class ActionLogUiTests
{
    private readonly HeadlessApp _app;

    public ActionLogUiTests(HeadlessApp app) => _app = app;

    private static IServiceProvider Core => TestEnvironment.Instance.Services;

    [Fact]
    public async Task MenuOpensTheLog_WithTheChanges()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_actlog"));
        await c.AddGroupAsync("Ч21", "31 32");
        await c.AddRunnerAsync("Бігун А", "5", "8100001", "Ч21", At(10, 0));
        await c.UpdateLinkAsync("Бігун А", 1, l => l.Chip = "8100009");
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenActionLogCommand.ExecuteAsync(null));
        var shell = Field<ShellViewModel>("_shell");
        await _app.WaitUntilAsync(() => shell.SelectedPage is ActionLogViewModel, what: "action log opened");
        var log = (ActionLogViewModel)shell.SelectedPage!;
        await _app.SettleAsync();

        // The chip edit, named after its runner, with the old and new value (the FSOU discount seeded on opening may be
        // newer — a system write is logged too).
        var chip = log.Rows.First(r => r.Kind == "Змінено");
        Assert.Equal("Учасник (день)", chip.Table);
        Assert.Equal("5 Бігун А", chip.Subject);
        Assert.Equal("1", chip.Day);
        Assert.Contains("Чіп: 8100001 → 8100009", chip.Details);
        Assert.Contains(log.Rows, r => r.Kind == "Додано" && r.Table == "Група" && r.Subject == "Ч21");
        await _app.ScreenshotAsync("action-log");
        Assert.Empty(_app.UiErrors);
    }

    [Fact]
    public async Task SettingsChange_ReadsAsWhatChanged()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_actlog_json"));
        var men = await c.AddGroupAsync("Ч21", "31 32");
        var women = await c.AddGroupAsync("Ж21", "31 32");
        var standing = new TeamStanding
        {
            Name = "КЧУ дорослі",
            GroupIds = [men.Id, women.Id],
            Days = [new TeamStandingDay { DayId = c.Day(1).Id, DayNumber = 1, Counted = true }],
        };
        var settings = new TeamStandingsSettings { Standings = [standing] };
        var store = Core.GetRequiredService<IEventStore>();
        await store.SaveTeamStandingsJsonAsync(c.Folder, System.Text.Json.JsonSerializer.Serialize(settings));
        standing.GroupIds = [men.Id];
        standing.Days[0].Counted = false;
        standing.TeamBy = TeamBy.Club;
        await store.SaveTeamStandingsJsonAsync(c.Folder, System.Text.Json.JsonSerializer.Serialize(settings));
        var runner = await c.AddRunnerAsync("Бігунка Б", "6", "8100002", "Ж21", At(10, 0));
        runner.Sex = OrientPyx.BusinessLogic.Enums.Sex.Female;
        runner.BirthDate = new DateTimeOffset(2001, 5, 3, 0, 0, 0, TimeSpan.Zero);
        await store.UpdateParticipantAsync(c.Folder, runner);
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenActionLogCommand.ExecuteAsync(null));
        var shell = Field<ShellViewModel>("_shell");
        await _app.WaitUntilAsync(() => shell.SelectedPage is ActionLogViewModel, what: "action log opened");
        var log = (ActionLogViewModel)shell.SelectedPage!;
        await _app.SettleAsync();

        // The standing is the object; below it what changed, codes in the page's words.
        var row = log.Rows.First(r => r.Table == "Налаштування загальнокомандного заліку" && r.Kind == "Змінено");
        Assert.Equal("КЧУ дорослі", row.Subject);
        Assert.Contains("Команда за: Регіоном → Клубом", row.Details);
        Assert.Contains("Групи: прибрано Ж21", row.Details);
        Assert.Contains("день 1 › Зараховується: так → ні", row.Details);
        Assert.DoesNotContain("{", row.Details);
        var added = log.Rows.First(r => r.Table == "Налаштування загальнокомандного заліку" && r.Kind == "Додано");
        Assert.Contains("Заліки: додано КЧУ дорослі", added.Details);
        var edits = string.Join("; ", log.Rows
            .Where(r => r.Table == "Учасник" && r.Kind == "Змінено" && r.Subject == "6 Бігунка Б")
            .Select(r => r.Details));
        Assert.Contains("Стать: — → Ж", edits);
        // A date alone, no midnight after it.
        Assert.Contains("Дата народження: 1990-01-15 → 2001-05-03", edits);
        Assert.DoesNotContain("00:00:00", edits);
        Assert.Empty(_app.UiErrors);
    }

    [Fact]
    public async Task CodesAndSettings_ReadInThePagesWords()
    {
        var c = await CompetitionBuilder.CreateAsync(Core, TestIds.Next("ui_actlog_codes"));
        var group = await c.AddGroupAsync("Ч21", "31 32");
        var women = await c.AddGroupAsync("Ж21", "31 32");
        var day = c.Day(1);
        var store = Core.GetRequiredService<IEventStore>();
        static string Json<T>(T value) => System.Text.Json.JsonSerializer.Serialize(value);

        // A result protocol: «Місце» hidden, the page turned to landscape.
        var protocol = new ResultProtocolSettings();
        await store.SaveResultProtocolJsonAsync(c.Folder, day.Id, Json(protocol));
        protocol.Columns.Single(x => x.Column == ProtocolColumn.Place).Visible = false;
        protocol.Orientation = ProtocolOrientation.Landscape;
        await store.SaveResultProtocolJsonAsync(c.Folder, day.Id, Json(protocol));

        // The classic draw: separated by region, the group's start moved.
        var draw = new DrawSettings { Rows = [new DrawGroupRowSettings { GroupId = group.Id, Start = "11:00:00" }] };
        await store.SaveDrawSettingsJsonAsync(c.Folder, day.Id, DrawSettingsKind.Classic, Json(draw));
        draw.Separation = DrawSeparationField.Region;
        draw.Rows[0].Start = "11:30:00";
        draw.Rows[0].Method = DrawMethod.Pursuit;
        draw.SeedingEnabled = true;
        draw.Seeding = new SeedingSettings { Source = SeedSource.PointsSum, Basis = DrawBasis.Points, FieldKey = "x", HigherIsStronger = false, Count = 5 };
        draw.Pursuit = new PursuitSettings { PointSeconds = 2, MaxGap = "00:20:00", RestartAfter = "00:25:00", Rest = PursuitRestMode.Mass };
        await store.SaveDrawSettingsJsonAsync(c.Folder, day.Id, DrawSettingsKind.Classic, Json(draw));

        // The monitor's columns lose «Клуб».
        var monitor = new MonitorSettings([MonitorFile.New("rez01.html", "Результати")], ResultColumnSelection.Default);
        await store.SaveMonitorJsonAsync(c.Folder, Json(monitor));
        monitor = monitor with
        {
            Columns = new ResultColumnSelection(ResultColumnSelection.Default.Keys.Where(k => k != "club").ToList())
            {
                Version = ResultColumnSelection.CurrentVersion,
            },
        };
        await store.SaveMonitorJsonAsync(c.Folder, Json(monitor));

        // A control point becomes the finish; the groups swap places in the day's list.
        var point = (await c.AddControlsAsync(1, "31")).Single();
        point.Type = ControlPointType.Finish;
        await store.UpdateControlPointAsync(c.Folder, point);
        await store.ReorderGroupDaySettingsAsync(c.Folder, day.Id, [women.Id, group.Id]);
        await OpenCompetitionAsync(c.Summary.Identifier);

        await _app.OnUiAsync(() => _app.Vm.OpenActionLogCommand.ExecuteAsync(null));
        var shell = Field<ShellViewModel>("_shell");
        await _app.WaitUntilAsync(() => shell.SelectedPage is ActionLogViewModel, what: "action log opened");
        var log = (ActionLogViewModel)shell.SelectedPage!;
        await _app.SettleAsync();
        ActionLogRowViewModel Changed(string table) => log.Rows.First(r => r.Table == table && r.Kind == "Змінено");

        var protocolRow = Changed("Налаштування протоколу результатів");
        Assert.Contains("Колонки › Місце › Показувати: так → ні", protocolRow.Details);
        Assert.Contains("Орієнтація сторінки: книжкова → альбомна", protocolRow.Details);

        var drawRow = Changed("Налаштування жеребкування");
        Assert.Equal("Класичне жеребкування", drawRow.Subject);
        Assert.Contains("Рознесення: За клубом → За регіоном", drawRow.Details);
        Assert.Contains("Ч21 › Старт: 11:00:00 → 11:30:00", drawRow.Details);
        Assert.Contains("Ч21 › Спосіб: Жереб → Гандикап", drawRow.Details);
        Assert.Contains("Посів › Джерело посіву: Місце попереднього дня → Сума «Очок»", drawRow.Details);
        Assert.Contains("Посів › Рахувати за: часом → очками", drawRow.Details);
        Assert.Contains("Гандикап › Решта: хвилинний старт за сумою → масовий", drawRow.Details);
        Assert.DoesNotMatch("[A-Za-z]{3,}", drawRow.Details);

        Assert.Contains("Колонки › вибрані: прибрано Клуб", Changed("Налаштування монітора").Details);
        Assert.Contains("Тип: Звичайний → Фініш", Changed("КП").Details);
        Assert.Contains("Позиція в списку: змінено", Changed("Група (налаштування дня)").Details);
        Assert.DoesNotContain(log.Rows, r => r.Details.Contains('{') || r.Details.Contains("Json"));
        Assert.Empty(_app.UiErrors);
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

    private T Field<T>(string name)
    {
        var field = typeof(MainWindowViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (T)field.GetValue(_app.Vm)!;
    }
}
