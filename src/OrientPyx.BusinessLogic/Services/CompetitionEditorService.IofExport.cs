using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Results;
using static OrientPyx.BusinessLogic.Services.Results.CourseCodes;

namespace OrientPyx.BusinessLogic.Services;

// «Експорт IOF XML»: the raw data of the IOF 3.0 ResultList / StartList of one day
// or several. One snapshot per day, then only computation over it — the same protocol rows, places, relay teams and
// splits the result protocol and the HTML splits show; the group strategies answer here so the builder needs none.
public sealed partial class CompetitionEditorService
{
    public async Task<IofExportData> GetIofExportDataAsync(
        IReadOnlyList<Guid> dayIds, IofListKind kind, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dayIds);
        if (CurrentEvent is null || dayIds.Count == 0)
            return IofExportData.Empty;

        var folder = FolderPath;
        var days = new List<IofDayExport>(dayIds.Count);
        CompetitionInfo? info = null;
        var dayCount = 0;
        foreach (var dayId in dayIds.Distinct())
        {
            var snapshot = await ReadJudgedSnapshotAsync(folder, dayId, cancellationToken);
            var day = snapshot.Days.FirstOrDefault(d => d.Id == dayId);
            if (day is null)
                continue; // a day deleted meanwhile is left out
            info ??= snapshot.Info;
            dayCount = snapshot.Days.Count;
            days.Add(await ReadIofDayAsync(folder, snapshot, day, kind, cancellationToken));
        }
        if (days.Count == 0)
            return IofExportData.Empty;
        days.Sort((a, b) => a.Race.DayNumber.CompareTo(b.Race.DayNumber));

        // Several days of results carry the «по сумі днів» total, by the «Підсумковий протокол» settings (null when the
        // competition has none — the page then seeds them from the app default, as the summary page does).
        SummaryProtocolData? summary = null;
        SummaryProtocolSettings? summarySettings = null;
        if (kind == IofListKind.ResultList && days.Count > 1)
        {
            summary = await GetSummaryProtocolDataAsync(cancellationToken);
            summarySettings = await GetSummaryProtocolSettingsAsync(cancellationToken);
        }

        return new IofExportData(
            new IofEventData((info?.Name ?? string.Empty).Trim(), (info?.Organisation ?? string.Empty).Trim(), dayCount),
            days, summary, summarySettings);
    }

    public async Task<IofCourseExportData> GetIofCourseExportDataAsync(Guid dayId, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return IofCourseExportData.Empty;

        var snapshot = await ReadJudgedSnapshotAsync(FolderPath, dayId, cancellationToken);
        if (snapshot.Days.FirstOrDefault(d => d.Id == dayId) is not { } day)
            return IofCourseExportData.Empty;

        var groups = snapshot.Groups.ToDictionary(g => g.Id);
        // The group of a number: the row's own, else the group of the day's team holding it.
        var teamsByNumber = snapshot.Teams
            .Where(t => t.Number is not null)
            .GroupBy(t => t.Number!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        var result = new List<IofCourseExportGroup>();
        foreach (var gs in snapshot.GroupDaySettings.OrderBy(s => s.Order))
        {
            if (!groups.TryGetValue(gs.GroupId, out var group))
                continue;
            var strategy = _strategies.For(gs.DisciplineOverride ?? day.DefaultDiscipline);
            var relay = strategy.Competitors == CompetitorModel.TeamWithLegs;
            var usesVariants = strategy.UsesCourseVariants || (relay && gs.CourseAssignmentMode != RelayCourseMode.Group);
            var variants = usesVariants
                ? snapshot.CourseVariants.Where(v => v.GroupId == gs.GroupId).OrderBy(v => v.Order).ToList()
                : [];
            var numbers = usesVariants
                ? snapshot.LegCourseAssignments
                    .Where(a => (a.GroupId ?? (teamsByNumber.TryGetValue(a.TeamNumber, out var t) ? t.GroupId : null)) == gs.GroupId)
                    .GroupBy(a => a.TeamNumber)
                    .Select(n => new IofCourseExportNumber(
                        n.Key,
                        relay && teamsByNumber.TryGetValue(n.Key, out var team) ? team.Name : null,
                        n.GroupBy(a => a.Leg).Select(l => new IofCourseExportLeg(l.Key, l.First().CourseKey)).ToList()))
                    .ToList()
                : [];
            result.Add(new IofCourseExportGroup(
                group.Name, gs.CourseOrder ?? string.Empty, gs.DistanceKm, relay, usesVariants,
                relay && gs.CourseAssignmentMode == RelayCourseMode.PerLeg, variants, numbers, gs.ClimbMeters));
        }

        var info = snapshot.Info;
        return new IofCourseExportData(
            (info?.Name ?? string.Empty).Trim(),
            (info?.Organisation ?? string.Empty).Trim(),
            IofRaceOf(day, info),
            snapshot.Days.Count,
            snapshot.ControlPoints,
            result);
    }

    public async Task<IofExportSettings?> GetIofExportSettingsAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return null;

        var json = await _eventStore.GetIofExportJsonAsync(FolderPath, cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<IofExportSettings>(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null; // a broken row reads as "never set"; the page starts from its defaults
        }
    }

    public Task SaveIofExportSettingsAsync(IofExportSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (CurrentEvent is null)
            return Task.CompletedTask;

        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        return _eventStore.SaveIofExportJsonAsync(FolderPath, json, cancellationToken);
    }

    // One day of the export from its snapshot.
    private async Task<IofDayExport> ReadIofDayAsync(
        string folder, EventDaySnapshot snapshot, EventDay day, IofListKind kind, CancellationToken cancellationToken)
    {
        var settingsByGroup = snapshot.GroupDaySettings.ToDictionary(s => s.GroupId);
        var groupName = snapshot.Groups.ToDictionary(g => g.Id, g => g.Name);
        var inputs = BuildDaySplitInputs(snapshot.ControlPoints);
        var countExcluded = new HashSet<string>(inputs.StartFinishCodes, StringComparer.OrdinalIgnoreCase);
        countExcluded.UnionWith(inputs.DisabledCodes);

        // What each group's discipline says — asked here, so the builder never sees a strategy.
        var classes = new Dictionary<string, IofClassInfo>(TextKey.Comparer);
        foreach (var s in snapshot.GroupDaySettings)
        {
            if (!groupName.TryGetValue(s.GroupId, out var name))
                continue;
            var strategy = _strategies.For(s.DisciplineOverride ?? day.DefaultDiscipline);
            classes.TryAdd(name.Trim(), new IofClassInfo(
                s.DistanceKm,
                ControlCountOf(s, strategy, countExcluded),
                strategy.Competitors,
                strategy.UsesControlPointPoints,
                HasLegCourses: strategy.Competitors == CompetitorModel.TeamWithLegs
                               && s.CourseAssignmentMode != RelayCourseMode.Group,
                ClimbMeters: s.ClimbMeters));
        }

        var links = DistinctLinks(snapshot.Links);
        ResultProtocolData? results = null;
        StartProtocolData? starts = null;
        IReadOnlyDictionary<Guid, ParticipantDayResult> byLink = new Dictionary<Guid, ParticipantDayResult>();
        IReadOnlyDictionary<Guid, SplitsView> splitsByLink = new Dictionary<Guid, SplitsView>();
        if (kind == IofListKind.ResultList)
        {
            (results, byLink) = await ReadResultProtocolDataAsync(folder, snapshot, day, cancellationToken);
            // An additional ranking («Абсолют») is a class of its own, of its groups' format.
            foreach (var section in results.Sections.Where(s => s.IsCombined))
                classes.TryAdd(section.Name.Trim(), new IofClassInfo(
                    section.DistanceKm, section.ControlCount, section.Competitors, section.UsesScore, HasLegCourses: false,
                    ClimbMeters: section.ClimbMeters));
            // The snapshot already holds the day's named courses — no separate read for the variants.
            var variantsByGroup = FinishEvaluator.BuildCourseVariants(
                _strategies, snapshot.CourseVariants, settingsByGroup, day.DefaultDiscipline,
                inputs.StartFinishCodes, inputs.DisabledCodes);
            splitsByLink = BuildDaySplitViews(
                day.DefaultDiscipline, links, snapshot.Participants, settingsByGroup, inputs,
                snapshot.FinishReadouts, variantsByGroup, byLink);
        }
        else if (kind == IofListKind.StartList)
            starts = ReadStartProtocolData(snapshot, day);

        // The names of the additional fields (the values are in the snapshot).
        var fields = snapshot.FieldValues.Any(v => !CustomField.IsSystemKey(v.Key))
            ? (await _eventStore.GetCustomFieldDefsAsync(folder, cancellationToken)).Select(CustomField.From).ToList()
            : [];

        return new IofDayExport(
            IofRaceOf(day, snapshot.Info),
            results,
            starts,
            classes,
            IofRunners(snapshot, day, links, settingsByGroup, inputs, byLink, splitsByLink, fields))
        {
            Entries = kind == IofListKind.EntryList ? IofEntries(snapshot, links, groupName) : []
        };
    }

    // The day's entries. The raised fee counts only while the competition charges one.
    private static List<IofEntryRow> IofEntries(
        EventDaySnapshot snapshot, IReadOnlyList<ParticipantDay> links, IReadOnlyDictionary<Guid, string> groupName)
    {
        var participants = snapshot.Participants.ToDictionary(p => p.Id);
        var clubs = snapshot.Clubs.ToDictionary(c => c.Id, c => c.Name);
        var regions = snapshot.Regions.ToDictionary(r => r.Id, r => r.Name);
        var teams = snapshot.Teams.ToDictionary(t => t.Id, t => new IofEntryTeam(
            t.Id, t.Number, t.Name.Trim(), NameOf(t.ClubId, clubs), NameOf(t.RegionId, regions)));
        var perDay = snapshot.Info?.PaymentPerDay ?? false;
        var raised = snapshot.Info?.RaisedFeeEnabled ?? false;

        var rows = new List<IofEntryRow>(links.Count);
        foreach (var link in links)
        {
            if (!participants.TryGetValue(link.ParticipantId, out var p))
                continue;
            rows.Add(new IofEntryRow(
                p.Id, p.FullName, p.BirthDate, NameOf(p.ClubId, clubs), NameOf(p.RegionId, regions),
                NameOf(link.GroupId, groupName), link.Chip.Trim(),
                PaymentValue.TryParse(perDay ? link.Payment : p.Payment, out var paid) && paid > 0m ? paid : null,
                raised && (perDay ? link.PaysRaisedFee : p.PaysRaisedFee),
                perDay, p.CreatedAt,
                link.TeamId is { } teamId ? teams.GetValueOrDefault(teamId) : null, link.Leg));
        }
        return rows;
    }

    private static string NameOf(Guid? id, IReadOnlyDictionary<Guid, string> names) =>
        id is { } key && names.TryGetValue(key, out var name) ? name.Trim() : string.Empty;

    // What IOF has no element for, by participant id. «Відомість надрукована» is the desk's mark, not the participant's data.
    private static Dictionary<Guid, IofPersonDetails> IofDetails(EventDaySnapshot snapshot, IReadOnlyList<CustomField> fields)
    {
        var schools = snapshot.Dusshes.ToDictionary(d => d.Id, d => d.Name);
        var written = fields
            .Where(f => !f.IsSystem && !CustomField.IsSystemKey(f.Key) && f.Key != CustomField.StatementPrintedKey)
            .OrderBy(f => f.Order)
            .ToList();
        var values = snapshot.FieldValues.ToLookup(v => v.ParticipantId);
        return snapshot.Participants.ToDictionary(p => p.Id, p =>
        {
            var own = written.Count == 0 ? [] : values[p.Id].ToDictionary(v => v.Key, v => v.Value.Trim());
            return new IofPersonDetails(
                NameOf(p.DusshId, schools), p.Rank.Trim(), p.Coach.Trim(), p.Representative.Trim(), p.SportsSociety.Trim(),
                p.IsFsouMember, p.ScoringTeamNumber,
                written.Where(f => own.GetValueOrDefault(f.Key) is { Length: > 0 })
                    .Select(f => new IofFieldValue(f.Key, f.Label.Trim(), f.Kind, own[f.Key]))
                    .ToList());
        });
    }

    // Every runner's extras on the day, by participant id: FSOU code, chip, assigned start, the start the discipline
    // resolves for the read-out (a relay leg: its leg start), splits and the named course run.
    private Dictionary<Guid, IofRunnerData> IofRunners(
        EventDaySnapshot snapshot, EventDay day, IReadOnlyList<ParticipantDay> links,
        IReadOnlyDictionary<Guid, GroupDaySettings> settingsByGroup, DaySplitInputs inputs,
        IReadOnlyDictionary<Guid, ParticipantDayResult> byLink, IReadOnlyDictionary<Guid, SplitsView> splitsByLink,
        IReadOnlyList<CustomField> fields)
    {
        var details = IofDetails(snapshot, fields);
        var participants = snapshot.Participants.ToDictionary(p => p.Id);
        var latestByChip = new Dictionary<string, FinishReadout>(TextKey.Comparer);
        foreach (var r in snapshot.FinishReadouts)
        {
            var key = r.ChipNumber.Trim();
            if (key.Length > 0 && (!latestByChip.TryGetValue(key, out var cur) || r.Order > cur.Order))
                latestByChip[key] = r;
        }
        var variants = snapshot.CourseVariants
            .GroupBy(v => (v.GroupId, Code: TextKey.Of(v.Code)))
            .ToDictionary(g => g.Key, g => g.First());

        var runners = new Dictionary<Guid, IofRunnerData>(links.Count);
        foreach (var link in links)
        {
            if (!participants.TryGetValue(link.ParticipantId, out var p))
                continue;
            byLink.TryGetValue(link.Id, out var result);
            splitsByLink.TryGetValue(link.Id, out var splits);

            DateTimeOffset? resolved = null;
            if (result?.Leg is { } leg && result.Team is not null)
                resolved = leg.Start;
            else if (latestByChip.TryGetValue(link.Chip.Trim(), out var readout))
            {
                GroupDaySettings? gs = link.GroupId is { } g && settingsByGroup.TryGetValue(g, out var s) ? s : null;
                resolved = _strategies.For(gs?.DisciplineOverride ?? day.DefaultDiscipline)
                    .ResolveStart(CourseCodes.StartOf(readout, link.StartTime, gs));
            }

            // The named course run: the scatter variant / leg course the splits were judged against, else (no read-out)
            // the leg's assigned course.
            IofRunnerCourse? course = null;
            var code = splits is { VariantCode.Length: > 0 } ? splits.VariantCode : result?.Leg?.CourseCode;
            if (!string.IsNullOrWhiteSpace(code) && link.GroupId is { } groupId)
            {
                variants.TryGetValue((groupId, TextKey.Of(code)), out var variant);
                var controls = splits is { Layout: SplitsLayout.Ordered } ? splits.ExpectedCount
                    : variant is not null ? CourseControls(variant.CourseOrder, inputs.StartFinishCodes, inputs.DisabledCodes).Count
                    : (int?)null;
                course = new IofRunnerCourse(
                    code.Trim(), variant?.SourceCourseName, variant?.SourceCourseFamily, controls is > 0 ? controls : null);
            }

            runners[p.Id] = new IofRunnerData(p.FsouCode.Trim(), link.Chip.Trim(), link.StartTime, resolved, splits, course, p.Sex,
                details[p.Id]);
        }
        return runners;
    }

    // The date the day's times are written on, and its offset: the day's own date, else the competition start + the day
    // number, else today. Read-out dates are not used — Sport Time writes a synthetic 2001-01-01.
    private static IofRaceData IofRaceOf(EventDay day, CompetitionInfo? info)
    {
        DateTimeOffset? dated = day.Date
            ?? (info?.StartDate is { } start ? start.AddDays(Math.Max(0, day.Number - 1)) : null);
        var date = dated is { } d ? DateOnly.FromDateTime(d.DateTime) : DateOnly.FromDateTime(DateTime.Today);
        var offset = dated?.Offset ?? TimeZoneInfo.Local.GetUtcOffset(date.ToDateTime(new TimeOnly(12, 0)));
        return new IofRaceData(day.Id, day.Number, date, offset, day.IsLocked);
    }
}
