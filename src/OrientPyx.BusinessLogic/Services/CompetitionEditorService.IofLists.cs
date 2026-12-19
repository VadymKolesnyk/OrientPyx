using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

// IOF 3.0 ClassList → the day's groups, OrganisationList → clubs / regions, and the <Event> header of a participant file →
// the competition's empty name / dates. Each
// runs twice: first with apply = false for the preview's counts, then with apply = true to write — the same rules both
// times. Writes go through the tracked store methods, so the page's undo step takes them back.
public sealed partial class CompetitionEditorService
{
    public async Task<IofClassListImport> ImportClassListAsync(
        IReadOnlyList<IofClassEntry> classes, bool apply, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(classes);
        if (CurrentEvent is null)
            return new IofClassListImport(0, 0, 0);

        var folder = FolderPath;
        var dayId = CurrentDayId;
        if (apply)
            await EnsureDayEditableAsync(dayId, cancellationToken);
        var groups = (await _eventStore.GetGroupsAsync(folder, cancellationToken)).ToList();
        var settings = await _eventStore.GetGroupDaySettingsAsync(folder, dayId, cancellationToken);
        var onDay = settings.Select(s => s.GroupId).ToHashSet();
        var nextOrder = settings.Count == 0 ? 1 : settings.Max(s => s.Order) + 1;
        var year = await GetCompetitionStartYearAsync(folder, cancellationToken);
        var dayIsRelay = IsRelay(CurrentDayDefaultDiscipline);

        int added = 0, updated = 0, unchanged = 0;
        foreach (var entry in classes)
        {
            var name = entry.Name.Trim();
            if (name.Length == 0)
                continue;
            // The file's ages as birth years: the youngest admitted (minAge) gives the latest year, the oldest the earliest.
            int? fileMin = entry.MaxAge is { } maxAge ? year - maxAge : null;
            int? fileMax = entry.MinAge is { } minAge ? year - minAge : null;
            var hasWindow = fileMin is not null || fileMax is not null;

            var group = groups.FirstOrDefault(g => TextKey.Same(g.Name, name));
            var fills = group is not null && group.MinBirthYear is null && group.MaxBirthYear is null && hasWindow;
            if (group is not null && onDay.Contains(group.Id))
            {
                // A relay group on the day without a number of legs takes the file's.
                var row = settings.FirstOrDefault(s => s.GroupId == group.Id);
                var fillsLegs = row is { LegCount: null } && entry.LegCount is not null
                                && IsRelay(row.DisciplineOverride ?? CurrentDayDefaultDiscipline);
                if (fills || fillsLegs)
                {
                    updated++;
                    if (apply && fills)
                        await _eventStore.UpdateGroupAgeWindowAsync(folder, group.Id, fileMin, fileMax, cancellationToken);
                    if (apply && fillsLegs)
                        await _eventStore.UpdateRelaySettingsAsync(folder, row!.Id, entry.LegCount, row.MassStartTime,
                            row.RestartTimesJson, row.RestartRanking, cancellationToken);
                }
                else
                {
                    unchanged++;
                }
                continue;
            }

            added++;
            if (!apply)
            {
                if (group is null)
                    groups.Add(new Group { Name = name });
                continue;
            }
            if (group is null)
            {
                var (min, max) = hasWindow ? (fileMin, fileMax) : Group.DeriveAgeWindow(name, year);
                group = new Group { Name = name, MinBirthYear = min, MaxBirthYear = max, MinAgeSum = Group.DeriveMinAgeSum(name) };
                await _eventStore.AddGroupAsync(folder, group, cancellationToken);
                groups.Add(group);
            }
            else if (fills)
            {
                await _eventStore.UpdateGroupAgeWindowAsync(folder, group.Id, fileMin, fileMax, cancellationToken);
            }
            await _eventStore.AddGroupDaySettingsAsync(
                folder,
                new GroupDaySettings
                {
                    EventDayId = dayId, GroupId = group.Id, Order = nextOrder++, LegCount = dayIsRelay ? entry.LegCount : null
                },
                cancellationToken);
            onDay.Add(group.Id);
        }
        return new IofClassListImport(added, updated, unchanged);
    }

    public async Task<IofOrganisationImport> ImportOrganisationsAsync(
        IReadOnlyList<IofOrganisationEntry> organisations, bool apply, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organisations);
        if (CurrentEvent is null)
            return new IofOrganisationImport(0, 0, 0);

        var folder = FolderPath;
        var regions = new HashSet<string>(
            (await _eventStore.GetRegionsAsync(folder, cancellationToken)).Select(r => r.Name.Trim()), TextKey.Comparer);
        var clubs = new HashSet<string>(
            (await _eventStore.GetClubsAsync(folder, cancellationToken)).Select(c => c.Name.Trim()), TextKey.Comparer);

        int clubsAdded = 0, regionsAdded = 0, existing = 0;
        foreach (var organisation in organisations)
        {
            var name = organisation.Name.Trim();
            if (name.Length == 0)
                continue;
            if (!(organisation.IsRegion ? regions : clubs).Add(name))
            {
                existing++;
                continue;
            }
            if (organisation.IsRegion)
            {
                regionsAdded++;
                if (apply)
                    await _eventStore.AddRegionAsync(folder, new Region { Name = name }, cancellationToken);
            }
            else
            {
                clubsAdded++;
                if (apply)
                    await _eventStore.AddClubAsync(folder, new Club { Name = name }, cancellationToken);
            }
        }
        return new IofOrganisationImport(clubsAdded, regionsAdded, existing);
    }

    public async Task<IofEventFill> FillFromIofEventAsync(
        IofEventInfo source, bool apply, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var none = new IofEventFill(null, null, null, []);
        if (CurrentEvent is null)
            return none;

        var folder = FolderPath;
        var info = await _eventStore.GetCompetitionInfoAsync(folder, cancellationToken);
        if (info is null)
            return none;

        var raceDates = source.Races.Where(r => r.Date is not null).Select(r => r.Date!.Value).ToList();
        var fileStart = source.StartDate ?? (raceDates.Count > 0 ? raceDates.Min() : null);
        var fileEnd = source.EndDate ?? (raceDates.Count > 0 ? raceDates.Max() : null);

        var name = string.IsNullOrWhiteSpace(info.Name) && source.Name.Trim() is { Length: > 0 } fileName ? fileName : null;
        var start = info.StartDate is null ? fileStart : null;
        var end = info.EndDate is null ? fileEnd : null;

        // The date of each race by its number; a file without races is one race on the event's date.
        var byNumber = source.Races.Count > 0
            ? source.Races.Where(r => r.Date is not null).GroupBy(r => r.Number).ToDictionary(g => g.Key, g => g.First().Date!.Value)
            : fileStart is { } only ? new Dictionary<int, DateOnly> { [1] = only } : [];
        var days = await _eventStore.GetDaysAsync(folder, cancellationToken);
        var dayDates = new List<IofDayDate>();
        foreach (var (number, date) in byNumber.OrderBy(p => p.Key))
        {
            var day = days.FirstOrDefault(d => d.Number == number);
            // A day the import has yet to create counts in the preview; when applying it is there or it is not.
            if (day is null ? !apply : day.Date is null && !day.IsLocked)
                dayDates.Add(new IofDayDate(number, date));
        }

        var fill = new IofEventFill(name, start, end, dayDates);
        if (!apply || fill.IsEmpty)
            return fill;

        if (name is not null || start is not null || end is not null)
        {
            if (name is not null)
                info.Name = name;
            if (start is { } s)
                info.StartDate = AsDate(s);
            if (end is { } e)
                info.EndDate = AsDate(e);
            await _eventStore.SaveCompetitionInfoAsync(folder, info, cancellationToken);
        }
        foreach (var dayDate in dayDates)
        {
            var day = days.First(d => d.Number == dayDate.DayNumber);
            day.Date = AsDate(dayDate.Date);
            await _eventStore.UpdateDayAsync(folder, day, cancellationToken);
        }
        return fill;
    }

    // A calendar date as the competition stores it (midnight, offset zero — as the assistant writes one).
    private static DateTimeOffset AsDate(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
