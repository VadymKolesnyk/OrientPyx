using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;
using OrientPyx.Tests.Support;
using static OrientPyx.Tests.DocShots.DemoCompetitions;

namespace OrientPyx.Tests.DocShots;

/// <summary>
/// The screenshots of the documentation site, one test per area (each opens what it needs, so the order does not
/// matter). Run only by <c>scripts/docs.ps1 -Shots</c> / the Docs workflow; the names are referenced from
/// <c>website/content</c> as <c>shots/&lt;name&gt;.png</c>.
/// </summary>
[Collection(AppCollection.Name)]
[Trait("Category", "DocShots")]
public sealed partial class DocShotTests
{
    private readonly DocShooter _s;

    public DocShotTests(HeadlessApp app) => _s = new DocShooter(app);

    [DocShotFact]
    public async Task Picker()
    {
        await _s.PrepareAsync();
        await _s.GoToPickerAsync();
        var selection = (EventSelectionViewModel)_s.Vm.CurrentView;
        await _s.OnUiAsync(() => selection.ShowHidden = false);
        await _s.WaitUntilAsync(() => All.All(id => selection.Events.Any(e => e.Identifier == id)), "demos listed");
        await _s.OnUiAsync(() => selection.SelectedEvent = selection.Events.First(e => e.Identifier == Cup));
        await _s.ShotAsync("picker", "Вікно вибору змагань: список демо-змагань, вибрано «Кубок міста».");

        await _s.OnUiAsync(() => selection.CreateCommand.Execute(null));
        await _s.SettleLongAsync();
        var create = (CreateEventViewModel)_s.Vm.CurrentView;
        await _s.OnUiAsync(() =>
        {
            create.Name = "Кубок міста з орієнтування 2027";
            create.Identifier = "kubok-2027";
            create.Venue = "Київ";
            create.DayCount = 2;
        });
        await _s.ShotAsync("create-competition", "Створення змагання: назва, ідентифікатор, місце, кількість днів.");
        await _s.OnUiAsync(() => create.CancelCommand.Execute(null));
        await _s.SettleLongAsync();
    }

    [DocShotFact]
    public async Task CupPages()
    {
        await _s.PrepareAsync();
        await _s.OpenAsync(Cup, day: 1);

        await _s.PageAsync<DashboardViewModel>(vm => vm.OpenDashboardCommand);
        await _s.ShotAsync("dashboard", "«Панель» Кубка міста, день 1.");

        await _s.PageAsync<CompetitionInfoViewModel>(vm => vm.OpenCompetitionInfoCommand);
        await _s.ShotAsync("competition-info", "«Змагання → Інформація»: назва, місце, організатор, суддівська колегія.");

        await _s.PageAsync<CompetitionDaysViewModel>(vm => vm.OpenCompetitionDaysCommand);
        await _s.ShotAsync("competition-days", "«Змагання → Дні»: два дні з датою, місцем і типом змагань.");

        await _s.PageAsync<ControlPointsViewModel>(vm => vm.OpenControlPointsCommand);
        await _s.ShotAsync("control-points", "«Змагання → КП»: контрольні пункти дня з координатами.");

        var groups = await _s.PageAsync<GroupsViewModel>(vm => vm.OpenGroupsCommand);
        await _s.ShotAsync("groups", "«Змагання → Групи»: групи дня з дистанцією, довжиною і кількістю КП.");

        await _s.PageAsync<ChipsViewModel>(vm => vm.OpenChipsCommand);
        await _s.ShotAsync("chips", "«Змагання → Чіпи»: прокатні чіпи з типом картки.");

        // «Здача чіпів»: all but a few of the issued chips handed back; the marks are taken off again for the other shots.
        await _s.OnUiAsync(() => ((ChipsViewModel)_s.Shell.SelectedPage!).OpenReturnCommand.Execute(null));
        await _s.WaitUntilAsync(() => _s.Shell.SelectedPage is ChipReturnViewModel, "chip return shown");
        await _s.SettleLongAsync();
        var chipReturn = (ChipReturnViewModel)_s.Shell.SelectedPage!;
        var issued = await _s.OnUiAsync(() => chipReturn.Rows.ToList());
        await _s.OnUiAsync(() => chipReturn.ToggleReturnedAsync(issued.Skip(6).Cast<object>().ToList()));
        await _s.OnUiAsync(() =>
        {
            chipReturn.FilePath = "return.csv";      // never a real path on a shot
            chipReturn.ManualNumber = issued[5].Number;
            return chipReturn.SubmitManualCommand.ExecuteAsync(null);
        });
        await _s.SettleLongAsync();
        await _s.ShotAsync("chip-return", "«Змагання → Чіпи → Здача чіпів»: останній зданий чіп, лічильник і нездані чіпи з тим, у кого вони були.");
        await _s.OnUiAsync(() => chipReturn.ToggleReturnedAsync(issued.Skip(5).Cast<object>().ToList()));

        await _s.PageAsync<RegionsViewModel>(vm => vm.OpenRegionsCommand);
        await _s.ShotAsync("regions", "«Змагання → Довідники → Регіони».");

        await _s.PageAsync<ClubsViewModel>(vm => vm.OpenClubsCommand);
        await _s.ShotAsync("clubs", "«Змагання → Довідники → Клуби».");

        // Both participant views start with the same personal columns; the shots keep only the ones that tell the views
        // apart, so the day blocks (roster, «Група» expanded per day) and the day's group / start / result columns are in
        // the frame (the view is reset afterwards).
        var participants = await _s.PageAsync<ParticipantsViewModel>(vm => vm.OpenParticipantsCommand);
        await SelectParticipantsDayAsync(participants, roster: true);
        var groupsBlock = participants.Blocks.First(b => b.Field == RosterField.Groups);
        await _s.OnUiAsync(() => participants.ToggleBlockCommand.Execute(groupsBlock));
        await _s.SettleLongAsync();
        var roster = await _s.FindAsync<SheetTable>("RosterTable");
        await KeepColumnsAsync(roster, "id:Participants.Col.Number", "id:Participants.Col.FullName", "id:Participants.Col.Club",
            "block:Groups:day1", "block:Groups:day2", "block:Chips", "block:StartTimes", "block:OutOfCompetition");
        await _s.ShotAsync("participants-roster",
            "«Учасники», режим «Мандатка»: блок «Група» розгорнуто по днях, «Чіп», «Час старту», «Поза конкурсом» згорнуті.");
        await _s.OnUiAsync(() =>
        {
            roster.ResetLayout();
            participants.ToggleBlockCommand.Execute(groupsBlock);
        });
        await _s.SettleLongAsync();

        await SelectParticipantsDayAsync(participants, roster: false);
        var day = await _s.FindAsync<SheetTable>("DayTable");
        await KeepColumnsAsync(day, "id:Participants.Col.Number", "id:Participants.Col.FullName", "id:Participants.Col.Group",
            "id:Participants.Col.Chip", "id:Participants.Col.StartTime", "id:Participants.Col.ActualStart",
            "id:Participants.Col.Finish", "id:Participants.Col.Result", "id:Participants.Col.Place");
        await _s.ShotAsync("participants-day", "«Учасники», таблиця дня 1: група, чіп, старт цього дня і колонки результатів.");
        await _s.OnUiAsync(() => day.ResetLayout());
        await _s.SettleLongAsync();

        await _s.PageAsync<EntryFeesViewModel>(vm => vm.OpenEntryFeesCommand);
        await _s.ShotAsync("entry-fees", "«Змагання → Довідники → Стартові внески».");

        await _s.PageAsync<DrawViewModel>(vm => vm.OpenDrawCommand);
        await _s.ShotAsync("draw", "«Старт → Жеребкування».");

        await _s.PageAsync<ClassicDrawViewModel>(vm => vm.OpenClassicDrawCommand);
        await _s.ShotAsync("classic-draw", "«Старт → Жеребкування», вкладка «Класичне».");

        await _s.PageAsync<MassStartDrawViewModel>(vm => vm.OpenMassStartDrawCommand);
        await _s.ShotAsync("mass-start-draw", "«Старт → Жеребкування → Масовий старт»: один старт на групу.");

        await _s.PageAsync<StartProtocolsViewModel>(vm => vm.OpenStartProtocolCommand);
        await _s.ShotAsync("start-protocol", "«Старт → Стартовий протокол»: налаштування і попередній перегляд.");

        await _s.PageAsync<StartProtocolsViewModel>(vm => vm.OpenStartProtocolJudgesCommand);
        await _s.ShotAsync("start-protocol-judges", "«Старт → Стартовий суддівський протокол».");

        await _s.PageAsync<MapCountsViewModel>(vm => vm.OpenMapCountsCommand);
        await _s.ShotAsync("map-counts", "«Старт → Кількість карт»: група × день.");

        await _s.PageAsync<ProtocolsViewModel>(vm => vm.OpenProtocolsCommand);
        await _s.ShotAsync("protocols", "«Результати → Протоколи результатів»: шаблон і попередній перегляд.");

        await _s.PageAsync<SummaryProtocolsViewModel>(vm => vm.OpenSummaryProtocolCommand);
        await _s.ShotAsync("summary-protocol", "«Результати → Протокол по сумі днів».");

        await TeamStandingsShotsAsync();

        await _s.PageAsync<SplitsExportViewModel>(vm => vm.OpenSplitsExportCommand);
        await _s.ShotAsync("splits-export", "«Результати → Спліти (HTML)».");

        await _s.PageAsync<IofExportViewModel>(vm => vm.OpenIofExportCommand);
        await _s.ShotAsync("iof-export", "«Результати → Результати й спліти (IOF XML)».");

        await _s.PageAsync<IofExportViewModel>(vm => vm.OpenIofStartListCommand);
        await _s.ShotAsync("iof-start-list", "«Старт → Стартовий протокол (IOF XML)».");

        var monitor = await _s.PageAsync<MonitorResultsViewModel>(vm => vm.OpenMonitorResultsCommand);
        await _s.ShotAsync("monitor", "«Результати → Результати на монітор».");
        await _s.OnUiAsync(() => monitor.AddFileCommand.Execute(null));
        await _s.SettleLongAsync();
        await _s.OnUiAsync(() =>
        {
            var file = monitor.Files.Last();
            monitor.SelectedFile = file;
            file.Title = "Діти: Ч12, Ж12";
            // A new file starts with every group ticked (= all groups): leave only the two the title names.
            foreach (var group in file.Groups)
                group.IsSelected = group.Name is "Ч12" or "Ж12";
        });
        await _s.SettleLongAsync();
        await _s.ShotAsync("monitor-file", "Файл монітора: заголовок, групи, оновлення й прокрутка.");

        var online = await _s.PageAsync<OnlineResultsViewModel>(vm => vm.OpenOnlineResultsCommand);
        await _s.ShotAsync("online-results", "«Результати → Онлайн-результати»: вкладка «Сайт OrientPyx».");

        // A made-up competition id and password (masked) on the MOP tab; the API tab as it starts — off.
        await _s.OnUiAsync(() =>
        {
            online.SelectedTabIndex = OnlineResultsViewModel.MopTab;
            online.Mop.CompetitionId = "12345";
            online.Mop.Password = "demo";
        });
        await _s.SettleLongAsync();
        await _s.ShotAsync("online-mop", "«Онлайн-результати → MOP»: сервер, що надсилати, ID і пароль змагань.");
        await _s.OnUiAsync(() => online.SelectedTabIndex = OnlineResultsViewModel.ApiTab);
        await _s.SettleLongAsync();
        await _s.ShotAsync("online-api", "«Онлайн-результати → API для табло».");

        // A made-up folder: never a real path on a shot.
        await _s.OnUiAsync(() =>
        {
            online.SelectedTabIndex = OnlineResultsViewModel.AutoExportTab;
            online.AutoExport.Folder = @"D:\LiveResults";
        });
        await _s.SettleLongAsync();
        await _s.ShotAsync("auto-export", "«Онлайн-результати → Автоекспорт»: папка, файли, інтервал і програма після запису.");
        await _s.OnUiAsync(() => online.SelectedTabIndex = OnlineResultsViewModel.SiteTab);

        await _s.PageAsync<PointsViewModel>(vm => vm.OpenPointsCommand);
        await _s.ShotAsync("points", "«Змагання → Глобальні довідники → Очки».");

        await _s.PageAsync<RanksViewModel>(vm => vm.OpenRanksCommand);
        await _s.ShotAsync("ranks", "«Змагання → Глобальні довідники → Розряди».");

        await _s.PageAsync<DusshViewModel>(vm => vm.OpenDusshCommand);
        await _s.ShotAsync("dussh", "«Змагання → Довідники → ДЮСШ».");
    }

    /// <summary>«Загальнокомандний залік» of the cup: its groups have no points rule, so the competition borrows the first
    /// rule of «Очки» as its default for these shots and gives it back after (the downloadable archive is exported
    /// before the shots, without it).</summary>
    private async Task TeamStandingsShotsAsync()
    {
        var store = TestEnvironment.Instance.Services.GetRequiredService<IEventStore>();
        var folder = _s.Session.CurrentEvent!.FolderPath;
        var info = (await store.GetCompetitionInfoAsync(folder))!;
        var rule = (await TestEnvironment.Instance.Services.GetRequiredService<IAppStore>().GetPointsRulesAsync()).First();
        info.DefaultPointsRuleId = rule.Id;
        await store.SaveCompetitionInfoAsync(folder, info);
        try
        {
            var page = await _s.PageAsync<TeamStandingsViewModel>(vm => vm.OpenTeamStandingsCommand);
            await _s.OnUiAsync(() =>
            {
                page.AddStandingCommand.Execute(null);
                page.StandingName = "Залік регіонів";
                page.SelectAllGroupsCommand.Execute(null);
                page.IndividualCount = 3;
            });
            await _s.SettleLongAsync();
            await _s.ShotAsync("team-standings", "«Результати → Загальнокомандний залік»: залік регіонів, підсумковий протокол.");

            await _s.OnUiAsync(() => page.SelectedDocument = page.DocumentOptions.First(o => o.Value == TeamStandingDocumentKind.List));
            await _s.SettleLongAsync();
            await _s.ShotAsync("team-standings-list", "Командний (списочний) протокол: учасники кожної команди з очками за дні.");
        }
        finally
        {
            info.DefaultPointsRuleId = null;
            await store.SaveCompetitionInfoAsync(folder, info);
        }
    }

    private async Task SelectParticipantsDayAsync(ParticipantsViewModel page, bool roster)
    {
        var day = _s.Session.CurrentDay?.Number;
        await _s.OnUiAsync(() => page.SelectedDay = page.DayOptions.First(d => roster ? d.IsRoster : !d.IsRoster && d.Day?.Number == day));
        await _s.SettleLongAsync();
        await _s.WaitUntilAsync(() => roster ? page.Roster.Count > 0 : page.Participants.Count > 0, "participant rows");
        await _s.SettleLongAsync();
    }

    /// <summary>Hides every column of <paramref name="table"/> but the ones with the given keys (undo with
    /// <see cref="SheetTable.ResetLayout"/>).</summary>
    private async Task KeepColumnsAsync(SheetTable table, params string[] keys)
    {
        var keep = keys.ToHashSet(StringComparer.Ordinal);
        await _s.OnUiAsync(() =>
        {
            foreach (var column in table.ToggleableColumns().Where(c => !keep.Contains(c.Key)).ToList())
                table.SetColumnHidden(column.Key, true);
        });
        await _s.SettleLongAsync();
    }
}
