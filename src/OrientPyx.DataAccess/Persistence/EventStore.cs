using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Persistence;

/// <summary>
/// EF Core implementation of <see cref="IEventStore"/> over per-competition databases.
/// Ordered reads sort by <c>Order</c> alone — a stable, unique-per-day key (each add is max+1);
/// there is deliberately no CreatedAt tie-break, since SQLite cannot ORDER BY a DateTimeOffset column.
/// </summary>
public sealed partial class EventStore : IEventStore
{
    public async Task EnsureCreatedAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(eventFolderPath);
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // Applies all pending migrations, creating the database on first open. New migrations
        // flow to every competition automatically the next time its database is opened; an up-to-date
        // database is only read (see DatabaseMigrator).
        await DatabaseMigrator.MigrateAsync(db, cancellationToken);
    }

    public async Task CheckpointAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        // No database file yet → nothing to checkpoint (and opening one would create an empty DB).
        var dbPath = Path.Combine(eventFolderPath, AppDatabasePaths.EventDatabaseFileName);
        if (!File.Exists(dbPath))
            return;

        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // TRUNCATE checkpoints all committed frames into event.db and then shrinks the -wal file to zero,
        // so the exported event.db holds every committed change on its own. Other open connections in this
        // process may write new WAL frames afterwards, but the zip loop still archives any -wal/-shm files,
        // so nothing is lost either way — this just makes the common case a self-contained event.db.
        await db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken);
    }

    public async Task ReleaseAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await CheckpointAsync(eventFolderPath, cancellationToken);

        // Microsoft.Data.Sqlite pools connections per connection string, so a disposed DbContext still
        // leaves the file open. Clearing the pools drops those handles; the next store call simply
        // opens a fresh connection. This is process-wide (every event DB), which is harmless — the
        // pool exists only to save re-open cost.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // The folder is about to be renamed, deleted or replaced: its undo history means nothing afterwards.
        Undo.UndoJournal.Shared.Forget(eventFolderPath);
    }

    public Task<UndoRevertResult> RevertUndoStepAsync(string eventFolderPath, Guid stepId, CancellationToken cancellationToken = default)
        => Undo.UndoReverter.RevertAsync(
            eventFolderPath, stepId, BusinessLogic.Services.Undo.UndoScope.Owner, Undo.UndoJournal.Shared, Undo.UndoRecorder.Log,
            cancellationToken);

    public async Task<CompetitionInfo?> GetCompetitionInfoAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.Competition.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
    }

    public async Task SaveCompetitionInfoAsync(string eventFolderPath, CompetitionInfo info, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Competition.FirstOrDefaultAsync(cancellationToken);
        if (existing is null)
        {
            db.Competition.Add(info);
        }
        else
        {
            existing.Name = info.Name;
            existing.Identifier = info.Identifier;
            existing.Venue = info.Venue;
            existing.Organisation = info.Organisation;
            existing.StartDate = info.StartDate;
            existing.EndDate = info.EndDate;
            existing.IsHidden = info.IsHidden;
            existing.RaisedFeeEnabled = info.RaisedFeeEnabled;
            existing.RaisedFeeAmount = info.RaisedFeeAmount;
            existing.ChipRentalPricePerDay = info.ChipRentalPricePerDay;
            existing.CourseSetter = info.CourseSetter;
            existing.CourseSetterCategory = info.CourseSetterCategory;
            existing.ChiefJudge = info.ChiefJudge;
            existing.ChiefJudgeCategory = info.ChiefJudgeCategory;
            existing.ChiefSecretary = info.ChiefSecretary;
            existing.ChiefSecretaryCategory = info.ChiefSecretaryCategory;
            existing.Jury = info.Jury;
            existing.DefaultPointsRuleId = info.DefaultPointsRuleId;
            existing.RosterEnabled = info.RosterEnabled;
            // PaymentPerDay is deliberately NOT copied here: switching that mode also migrates every
            // participant's payment value, so it has its own writer (SetPaymentPerDayAsync). A page that
            // saves a stale CompetitionInfo must not silently flip the mode back.
            // PointsRulesJson likewise has its own writer (SetPointsRulesJsonAsync): a page holding an older
            // CompetitionInfo must not drop the rule copies written since. PluginsJson too (SetPluginsJsonAsync).
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetPointsRulesJsonAsync(string eventFolderPath, string? json, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Competition.FirstOrDefaultAsync(cancellationToken);
        if (existing is null)
            return;

        existing.PointsRulesJson = string.IsNullOrWhiteSpace(json) ? null : json;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetPluginsJsonAsync(string eventFolderPath, string? json, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Competition.FirstOrDefaultAsync(cancellationToken);
        if (existing is null)
            return;

        existing.PluginsJson = string.IsNullOrWhiteSpace(json) ? null : json;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetHiddenAsync(string eventFolderPath, bool hidden, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Competition.FirstOrDefaultAsync(cancellationToken);
        if (existing is null)
            return;

        existing.IsHidden = hidden;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetRosterEnabledAsync(string eventFolderPath, bool enabled, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Competition.FirstOrDefaultAsync(cancellationToken);
        if (existing is null)
            return;

        existing.RosterEnabled = enabled;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EventDay>> GetDaysAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.Days
            .AsNoTracking()
            .OrderBy(d => d.Number)
            .ToListAsync(cancellationToken);
    }

    public async Task AddDayAsync(string eventFolderPath, EventDay day, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.Days.Add(day);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateDayAsync(string eventFolderPath, EventDay day, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Days.FirstOrDefaultAsync(d => d.Id == day.Id, cancellationToken);
        if (existing is null)
            return;

        existing.Date = day.Date;
        existing.Venue = day.Venue;
        existing.DefaultDiscipline = day.DefaultDiscipline;
        existing.IsLocked = day.IsLocked;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateDayNumberAsync(string eventFolderPath, Guid dayId, int newNumber, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Days.FirstOrDefaultAsync(d => d.Id == dayId, cancellationToken);
        if (existing is null)
            return;

        existing.Number = newNumber;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteDayAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Days.FirstOrDefaultAsync(d => d.Id == dayId, cancellationToken);
        if (existing is null)
            return;

        // Everything that belongs to the day goes with it, in one transaction (the links are convention-only, so
        // nothing cascades by itself). Participants stay: one left with no day shows in «Мандатка» with none.
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.ParticipantDays.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.FinishReadouts.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.ControlPoints.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.GroupDaySettings.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.GroupCourseVariants.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.Teams.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.LegCourseAssignments.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.TeamRankings.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.TeamRankingGroups.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.ResultProtocolSettings.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.StartProtocolSettings.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.DrawSettings.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        await db.PluginSettings.Where(x => x.EventDayId == dayId).ExecuteDeleteAsync(cancellationToken);
        db.Days.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ControlPoint>> GetControlPointsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.ControlPoints
            .AsNoTracking()
            .Where(cp => cp.EventDayId == dayId)
            .OrderBy(cp => cp.Order)
            .ToListAsync(cancellationToken);
    }

    public async Task AddControlPointAsync(string eventFolderPath, ControlPoint point, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.ControlPoints.Add(point);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task AddControlPointsAsync(string eventFolderPath, IReadOnlyList<ControlPoint> points, CancellationToken cancellationToken = default)
    {
        if (points.Count == 0)
            return;

        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.ControlPoints.AddRange(points);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ReplaceControlPointsAsync(string eventFolderPath, Guid dayId, IReadOnlyList<ControlPoint> points, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ControlPoints
            .Where(cp => cp.EventDayId == dayId)
            .ToListAsync(cancellationToken);
        db.ControlPoints.RemoveRange(existing);

        if (points.Count > 0)
            db.ControlPoints.AddRange(points);

        // One SaveChanges so a failure leaves the day's points untouched rather than half-replaced.
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateControlPointAsync(string eventFolderPath, ControlPoint point, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ControlPoints.FirstOrDefaultAsync(cp => cp.Id == point.Id, cancellationToken);
        if (existing is null)
            return;

        existing.Code = point.Code;
        existing.Latitude = point.Latitude;
        existing.Longitude = point.Longitude;
        // The map position (from the course import, or the assistant's upsert_controls); the «КП» page round-trips it.
        existing.MapX = point.MapX;
        existing.MapY = point.MapY;
        existing.MapScale = point.MapScale;
        existing.Type = point.Type;
        existing.Points = point.Points;
        existing.IsDisabled = point.IsDisabled;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteControlPointAsync(string eventFolderPath, Guid pointId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ControlPoints.FirstOrDefaultAsync(cp => cp.Id == pointId, cancellationToken);
        if (existing is null)
            return;

        db.ControlPoints.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> SetControlPointsDisabledAsync(
        string eventFolderPath, Guid dayId, IReadOnlyCollection<Guid> disabledPointIds,
        CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var disabled = disabledPointIds as ISet<Guid> ?? disabledPointIds.ToHashSet();
        var points = await db.ControlPoints
            .Where(cp => cp.EventDayId == dayId)
            .ToListAsync(cancellationToken);

        var changed = 0;
        foreach (var cp in points)
        {
            var shouldDisable = disabled.Contains(cp.Id);
            if (cp.IsDisabled == shouldDisable)
                continue;
            cp.IsDisabled = shouldDisable;
            changed++;
        }

        if (changed > 0)
            await db.SaveChangesAsync(cancellationToken);
        return changed;
    }

    public async Task<IReadOnlyList<Group>> GetGroupsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.Groups
            .AsNoTracking()
            .OrderBy(g => g.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task AddGroupAsync(string eventFolderPath, Group group, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.Groups.Add(group);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateGroupAsync(string eventFolderPath, Group group, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Groups.FirstOrDefaultAsync(g => g.Id == group.Id, cancellationToken);
        if (existing is null)
            return;

        existing.Name = group.Name;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteGroupAsync(string eventFolderPath, Guid groupId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Groups.FirstOrDefaultAsync(g => g.Id == groupId, cancellationToken);
        if (existing is null)
            return;

        await RemoveFromTeamRankingsAsync(db, groupId, dayId: null, cancellationToken);
        db.Groups.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task MergeGroupAsync(string eventFolderPath, Guid sourceGroupId, Guid targetGroupId, CancellationToken cancellationToken = default)
    {
        if (sourceGroupId == targetGroupId)
            return;

        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var source = await db.Groups.FirstOrDefaultAsync(g => g.Id == sourceGroupId, cancellationToken);
        var target = await db.Groups.FirstOrDefaultAsync(g => g.Id == targetGroupId, cancellationToken);
        if (source is null || target is null)
            return;

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        // Day membership: a day the target doesn't run on takes the source's settings as-is; a day both
        // run on keeps the target's settings and drops the source's.
        var targetDays = await db.GroupDaySettings
            .Where(s => s.GroupId == targetGroupId)
            .Select(s => s.EventDayId)
            .ToListAsync(cancellationToken);
        var sourceSettings = await db.GroupDaySettings
            .Where(s => s.GroupId == sourceGroupId)
            .ToListAsync(cancellationToken);
        foreach (var settings in sourceSettings)
        {
            if (targetDays.Contains(settings.EventDayId))
                db.GroupDaySettings.Remove(settings);
            else
                settings.GroupId = targetGroupId;
        }

        // Scatter variants follow the same rule, per day.
        var targetVariantDays = await db.GroupCourseVariants
            .Where(v => v.GroupId == targetGroupId)
            .Select(v => v.EventDayId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var sourceVariants = await db.GroupCourseVariants
            .Where(v => v.GroupId == sourceGroupId)
            .ToListAsync(cancellationToken);
        foreach (var variant in sourceVariants)
        {
            if (targetVariantDays.Contains(variant.EventDayId))
                db.GroupCourseVariants.Remove(variant);
            else
                variant.GroupId = targetGroupId;
        }

        await MergeTeamRankingsAsync(db, sourceGroupId, targetGroupId, cancellationToken);

        // Group-level fields the target lacks are taken from the source.
        target.EntryFee ??= source.EntryFee;
        target.MinBirthYear ??= source.MinBirthYear;
        target.MaxBirthYear ??= source.MaxBirthYear;

        db.Groups.Remove(source);
        await db.SaveChangesAsync(cancellationToken);

        // Tracked updates (not ExecuteUpdate), so the undo journal sees every moved row.
        foreach (var link in await db.ParticipantDays.Where(pd => pd.GroupId == sourceGroupId).ToListAsync(cancellationToken))
        {
            link.GroupId = targetGroupId;
            await FillSexFromGroupAsync(db, link.ParticipantId, targetGroupId, cancellationToken);
        }

        // Relay teams of the merged group move with their runners.
        foreach (var team in await db.Teams.Where(t => t.GroupId == sourceGroupId).ToListAsync(cancellationToken))
            team.GroupId = targetGroupId;
        await db.SaveChangesAsync(cancellationToken);

        await tx.CommitAsync(cancellationToken);
    }

    public async Task UpdateGroupEntryFeeAsync(string eventFolderPath, Guid groupId, decimal? entryFee, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Groups.FirstOrDefaultAsync(g => g.Id == groupId, cancellationToken);
        if (existing is null)
            return;

        existing.EntryFee = entryFee;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateGroupAgeWindowAsync(string eventFolderPath, Guid groupId, int? minBirthYear, int? maxBirthYear, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Groups.FirstOrDefaultAsync(g => g.Id == groupId, cancellationToken);
        if (existing is null)
            return;

        existing.MinBirthYear = minBirthYear;
        existing.MaxBirthYear = maxBirthYear;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateGroupMinAgeSumAsync(string eventFolderPath, Guid groupId, int? minAgeSum, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Groups.FirstOrDefaultAsync(g => g.Id == groupId, cancellationToken);
        if (existing is null)
            return;

        existing.MinAgeSum = minAgeSum;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<GroupDaySettings>> GetGroupDaySettingsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.GroupDaySettings
            .AsNoTracking()
            .Where(s => s.EventDayId == dayId)
            .OrderBy(s => s.Order)
            .ToListAsync(cancellationToken);
    }

    public async Task<int> CountGroupDaySettingsForGroupAsync(string eventFolderPath, Guid groupId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.GroupDaySettings.CountAsync(s => s.GroupId == groupId, cancellationToken);
    }

    public async Task AddGroupDaySettingsAsync(string eventFolderPath, GroupDaySettings settings, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.GroupDaySettings.Add(settings);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task AddGroupDaySettingsRangeAsync(string eventFolderPath, IReadOnlyList<GroupDaySettings> settings, CancellationToken cancellationToken = default)
    {
        if (settings.Count == 0)
            return;

        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.GroupDaySettings.AddRange(settings);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateGroupDaySettingsAsync(string eventFolderPath, GroupDaySettings settings, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.GroupDaySettings.FirstOrDefaultAsync(s => s.Id == settings.Id, cancellationToken);
        if (existing is null)
            return;

        existing.CourseOrder = settings.CourseOrder;
        existing.DistanceKm = settings.DistanceKm;
        existing.ClimbMeters = settings.ClimbMeters;
        existing.DisciplineOverride = settings.DisciplineOverride;
        existing.TimeLimitSeconds = settings.TimeLimitSeconds;
        existing.MaxLateSeconds = settings.MaxLateSeconds;
        existing.PunchIntervalSeconds = settings.PunchIntervalSeconds;
        existing.RequiredControlCount = settings.RequiredControlCount;
        existing.PenaltyPerMinute = settings.PenaltyPerMinute;
        existing.CourseSetter = settings.CourseSetter;
        existing.CourseSetterCategory = settings.CourseSetterCategory;
        existing.PointsRuleId = settings.PointsRuleId;
        existing.RankLevel = settings.RankLevel;
        existing.MasterCount = settings.MasterCount;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetClockOffsetsAsync(
        string eventFolderPath, Guid dayId, string json, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var day = await db.Days.FirstOrDefaultAsync(d => d.Id == dayId, cancellationToken);
        if (day is null)
            return;
        json = (json ?? string.Empty).Trim();
        if (day.ClockOffsetsJson == json)
            return;
        day.ClockOffsetsJson = json;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> SetNeutralLegsAsync(
        string eventFolderPath, Guid dayId, IReadOnlyDictionary<Guid, string> legsByGroup,
        CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var rows = await db.GroupDaySettings
            .Where(s => s.EventDayId == dayId)
            .ToListAsync(cancellationToken);

        var changed = 0;
        foreach (var row in rows)
        {
            if (!legsByGroup.TryGetValue(row.GroupId, out var legs))
                continue;
            legs = (legs ?? string.Empty).Trim();
            if (row.NeutralLegs == legs)
                continue;
            row.NeutralLegs = legs;
            changed++;
        }

        if (changed > 0)
            await db.SaveChangesAsync(cancellationToken);
        return changed;
    }

    public async Task ReorderGroupDaySettingsAsync(string eventFolderPath, Guid dayId, IReadOnlyList<Guid> groupIdsInOrder, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var rows = await db.GroupDaySettings
            .Where(s => s.EventDayId == dayId)
            .ToListAsync(cancellationToken);

        // Listed groups first, in list order; the rest keep their relative order after them.
        var rank = new Dictionary<Guid, int>();
        foreach (var id in groupIdsInOrder)
            rank.TryAdd(id, rank.Count);
        var ordered = rows
            .OrderBy(s => rank.TryGetValue(s.GroupId, out var r) ? r : int.MaxValue)
            .ThenBy(s => s.Order)
            .ToList();

        for (var i = 0; i < ordered.Count; i++)
            ordered[i].Order = i + 1; // tracked: only the rows whose number changes are written (and journalled)
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteGroupDaySettingsAsync(string eventFolderPath, Guid settingsId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.GroupDaySettings.FirstOrDefaultAsync(s => s.Id == settingsId, cancellationToken);
        if (existing is null)
            return;

        await RemoveFromTeamRankingsAsync(db, existing.GroupId, existing.EventDayId, cancellationToken);
        db.GroupDaySettings.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<GroupCourseVariant>> GetCourseVariantsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.GroupCourseVariants
            .AsNoTracking()
            .Where(v => v.EventDayId == dayId)
            .OrderBy(v => v.Order)
            .ToListAsync(cancellationToken);
    }

    public async Task ReplaceCourseVariantsForGroupAsync(string eventFolderPath, Guid dayId, Guid groupId, IReadOnlyList<GroupCourseVariant> variants, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        // Clear the group's existing variants for the day, then insert the new set — one transaction so a
        // re-import never leaves a mix of old and new orders. An empty list simply clears them.
        var existing = await db.GroupCourseVariants
            .Where(v => v.EventDayId == dayId && v.GroupId == groupId)
            .ToListAsync(cancellationToken);
        if (existing.Count > 0)
            db.GroupCourseVariants.RemoveRange(existing);

        if (variants.Count > 0)
            db.GroupCourseVariants.AddRange(variants);

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RentalChip>> GetRentalChipsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.RentalChips
            .AsNoTracking()
            .OrderBy(c => c.Number)
            .ToListAsync(cancellationToken);
    }

    public async Task AddRentalChipAsync(string eventFolderPath, RentalChip chip, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.RentalChips.Add(chip);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task AddRentalChipsAsync(string eventFolderPath, IReadOnlyList<RentalChip> chips, CancellationToken cancellationToken = default)
    {
        if (chips.Count == 0)
            return;

        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.RentalChips.AddRange(chips);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateRentalChipAsync(string eventFolderPath, RentalChip chip, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.RentalChips.FirstOrDefaultAsync(c => c.Id == chip.Id, cancellationToken);
        if (existing is null)
            return;

        existing.Number = chip.Number;
        existing.Note = chip.Note;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> SetRentalChipsReturnedAsync(string eventFolderPath, IReadOnlyList<Guid> chipIds, DateTimeOffset? returnedAt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chipIds);
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        // Tracked (not a bulk update), so the change can be undone. The pool is small: matched in memory.
        var ids = chipIds.ToHashSet();
        var changed = 0;
        foreach (var chip in await db.RentalChips.ToListAsync(cancellationToken))
        {
            if (!ids.Contains(chip.Id) || chip.ReturnedAt.HasValue == returnedAt.HasValue)
                continue;
            chip.ReturnedAt = returnedAt;
            changed++;
        }
        if (changed > 0)
            await db.SaveChangesAsync(cancellationToken);
        return changed;
    }

    public async Task DeleteRentalChipAsync(string eventFolderPath, Guid chipId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.RentalChips.FirstOrDefaultAsync(c => c.Id == chipId, cancellationToken);
        if (existing is null)
            return;

        db.RentalChips.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> DeleteAllRentalChipsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.RentalChips.ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Region>> GetRegionsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.Regions
            .AsNoTracking()
            .OrderBy(r => r.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task AddRegionAsync(string eventFolderPath, Region region, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.Regions.Add(region);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateRegionAsync(string eventFolderPath, Region region, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Regions.FirstOrDefaultAsync(r => r.Id == region.Id, cancellationToken);
        if (existing is null)
            return;

        existing.Name = region.Name;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteRegionAsync(string eventFolderPath, Guid regionId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Regions.FirstOrDefaultAsync(r => r.Id == regionId, cancellationToken);
        if (existing is null)
            return;

        db.Regions.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ClearParticipantsRegionAsync(string eventFolderPath, Guid regionId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // Tracked (not ExecuteUpdate), so the undo journal sees every cleared participant.
        var participants = await db.Participants.Where(p => p.RegionId == regionId).ToListAsync(cancellationToken);
        if (participants.Count == 0)
            return;
        foreach (var participant in participants)
            participant.RegionId = null;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Club>> GetClubsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.Clubs
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task AddClubAsync(string eventFolderPath, Club club, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.Clubs.Add(club);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateClubAsync(string eventFolderPath, Club club, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Clubs.FirstOrDefaultAsync(c => c.Id == club.Id, cancellationToken);
        if (existing is null)
            return;

        existing.Name = club.Name;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteClubAsync(string eventFolderPath, Guid clubId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Clubs.FirstOrDefaultAsync(c => c.Id == clubId, cancellationToken);
        if (existing is null)
            return;

        db.Clubs.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ClearParticipantsClubAsync(string eventFolderPath, Guid clubId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // Tracked (not ExecuteUpdate), so the undo journal sees every cleared participant.
        var participants = await db.Participants.Where(p => p.ClubId == clubId).ToListAsync(cancellationToken);
        if (participants.Count == 0)
            return;
        foreach (var participant in participants)
            participant.ClubId = null;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Dussh>> GetDusshesAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.Dusshes
            .AsNoTracking()
            .OrderBy(d => d.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task AddDusshAsync(string eventFolderPath, Dussh dussh, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.Dusshes.Add(dussh);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateDusshAsync(string eventFolderPath, Dussh dussh, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Dusshes.FirstOrDefaultAsync(d => d.Id == dussh.Id, cancellationToken);
        if (existing is null)
            return;

        existing.Name = dussh.Name;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteDusshAsync(string eventFolderPath, Guid dusshId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Dusshes.FirstOrDefaultAsync(d => d.Id == dusshId, cancellationToken);
        if (existing is null)
            return;

        db.Dusshes.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ClearParticipantsDusshAsync(string eventFolderPath, Guid dusshId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // Tracked (not ExecuteUpdate), so the undo journal sees every cleared participant.
        var participants = await db.Participants.Where(p => p.DusshId == dusshId).ToListAsync(cancellationToken);
        if (participants.Count == 0)
            return;
        foreach (var participant in participants)
            participant.DusshId = null;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Participant>> GetParticipantsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.Participants
            .AsNoTracking()
            .OrderBy(p => p.FullName)
            .ToListAsync(cancellationToken);
    }

    public async Task AddParticipantAsync(string eventFolderPath, Participant participant, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.Participants.Add(participant);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateParticipantAsync(string eventFolderPath, Participant participant, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Participants.FirstOrDefaultAsync(p => p.Id == participant.Id, cancellationToken);
        if (existing is null)
            return;

        existing.FullName = participant.FullName;
        existing.Number = participant.Number;
        existing.Rank = participant.Rank;
        existing.Coach = participant.Coach;
        existing.BirthDate = participant.BirthDate;
        existing.RegionId = participant.RegionId;
        existing.ClubId = participant.ClubId;
        existing.DusshId = participant.DusshId;
        existing.Representative = participant.Representative;
        existing.FsouCode = participant.FsouCode;
        existing.IsFsouMember = participant.IsFsouMember;
        existing.Payment = participant.Payment;
        existing.Note = participant.Note;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetParticipantRegionAsync(string eventFolderPath, Guid participantId, Guid? regionId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Participants.FirstOrDefaultAsync(p => p.Id == participantId, cancellationToken);
        if (existing is null)
            return;

        existing.RegionId = regionId;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetParticipantClubAsync(string eventFolderPath, Guid participantId, Guid? clubId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Participants.FirstOrDefaultAsync(p => p.Id == participantId, cancellationToken);
        if (existing is null)
            return;

        existing.ClubId = clubId;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetParticipantDusshAsync(string eventFolderPath, Guid participantId, Guid? dusshId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Participants.FirstOrDefaultAsync(p => p.Id == participantId, cancellationToken);
        if (existing is null)
            return;

        existing.DusshId = dusshId;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteParticipantAsync(string eventFolderPath, Guid participantId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Participants.FirstOrDefaultAsync(p => p.Id == participantId, cancellationToken);
        if (existing is null)
            return;

        // ParticipantId is a foreign key by convention only (no navigation / DB cascade), so removing
        // the participant does NOT clean up its per-day links or discount links — they would be left
        // orphaned. Orphaned ParticipantDay rows are invisible to the roster/day-grid (which join to an
        // existing participant) but the dashboard counts raw links, so they inflate «Учасників на дні»
        // and show up as phantom «На дистанції». Delete them here so the roster delete is a full cascade,
        // matching the day-grid path (RemoveParticipantFromDayAsync) that removes the link before the person.
        // Tracked deletes (not ExecuteDelete): the undo journal sees every removed row, and one SaveChanges makes the
        // whole cascade atomic. A participant has a handful of rows, so this costs nothing.
        db.ParticipantDays.RemoveRange(await db.ParticipantDays
            .Where(p => p.ParticipantId == participantId)
            .ToListAsync(cancellationToken));
        db.ParticipantDiscounts.RemoveRange(await db.ParticipantDiscounts
            .Where(p => p.ParticipantId == participantId)
            .ToListAsync(cancellationToken));
        // Additional-field values are keyed by participant by convention only too (Р-16).
        db.ParticipantFieldValues.RemoveRange(await db.ParticipantFieldValues
            .Where(v => v.ParticipantId == participantId)
            .ToListAsync(cancellationToken));

        db.Participants.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> DeleteAllParticipantsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // Drop the per-day links (and the relay teams they form) and discount links first, then the participants.
        await db.ParticipantDays.ExecuteDeleteAsync(cancellationToken);
        await db.Teams.ExecuteDeleteAsync(cancellationToken);
        await db.ParticipantDiscounts.ExecuteDeleteAsync(cancellationToken);
        await db.ParticipantFieldValues.ExecuteDeleteAsync(cancellationToken);
        return await db.Participants.ExecuteDeleteAsync(cancellationToken);
    }

    public async Task SetParticipantPaysRaisedFeeAsync(string eventFolderPath, Guid participantId, bool paysRaisedFee, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.Participants.FirstOrDefaultAsync(p => p.Id == participantId, cancellationToken);
        if (existing is null)
            return;

        existing.PaysRaisedFee = paysRaisedFee;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> SetParticipantsCheckedInAsync(string eventFolderPath, IReadOnlyList<Guid> participantIds, bool checkedIn, CancellationToken cancellationToken = default)
    {
        if (participantIds.Count == 0)
            return 0;
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var ids = participantIds.ToHashSet();
        var participants = await db.Participants
            .Where(p => ids.Contains(p.Id) && p.CheckedIn != checkedIn)
            .ToListAsync(cancellationToken);
        foreach (var p in participants)
            p.CheckedIn = checkedIn;
        await db.SaveChangesAsync(cancellationToken);
        return participants.Count;
    }

    public async Task<IReadOnlyList<ParticipantDiscount>> GetParticipantDiscountsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.ParticipantDiscounts
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    public async Task SetParticipantDiscountAsync(string eventFolderPath, Guid participantId, Guid discountId, bool on, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ParticipantDiscounts
            .FirstOrDefaultAsync(p => p.ParticipantId == participantId && p.DiscountId == discountId, cancellationToken);

        if (on)
        {
            if (existing is null)
                db.ParticipantDiscounts.Add(new ParticipantDiscount { ParticipantId = participantId, DiscountId = discountId });
        }
        else if (existing is not null)
        {
            db.ParticipantDiscounts.Remove(existing);
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ParticipantDay>> GetParticipantDaysAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.ParticipantDays
            .AsNoTracking()
            .Where(p => p.EventDayId == dayId)
            .OrderBy(p => p.Order)
            .ToListAsync(cancellationToken);
    }

    public async Task<Guid> SetParticipantDayGroupAsync(
        string eventFolderPath, Guid participantId, Guid dayId, Guid? groupId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        // Look-up and insert share one transaction so a concurrent caller can't slip between them and add
        // a second link for the same (day, participant). The unique index is the backstop; this keeps the
        // common path from ever hitting it.
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        var existing = await db.ParticipantDays
            .FirstOrDefaultAsync(p => p.EventDayId == dayId && p.ParticipantId == participantId, cancellationToken);

        if (existing is null)
        {
            // Joining the day: the link carries the chosen group; order continues the day's grid.
            var maxOrder = await db.ParticipantDays
                .Where(p => p.EventDayId == dayId)
                .Select(p => (int?)p.Order)
                .MaxAsync(cancellationToken) ?? 0;

            var link = new ParticipantDay
            {
                EventDayId = dayId,
                ParticipantId = participantId,
                Order = maxOrder + 1,
                GroupId = groupId
            };
            db.ParticipantDays.Add(link);
            await FillSexFromGroupAsync(db, participantId, groupId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return link.Id;
        }

        // Already a member: change only the group, preserving the day's chip/order/start time.
        if (existing.GroupId != groupId)
            await FillSexFromGroupAsync(db, participantId, groupId, cancellationToken);
        existing.GroupId = groupId;
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return existing.Id;
    }

    public async Task<EventDaySnapshot> GetDaySnapshotAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        // ONE connection, ONE transaction for every table below. Each read otherwise opens its own
        // connection, and under WAL each connection takes its own read snapshot — so a write landing
        // between two reads (a draw saving while a protocol page reloads) would give one list the old
        // rows and the next list the new ones. The built document then showed rows twice, in a broken
        // order. A single transaction pins one snapshot for the whole set.
        // DEFERRED, not Microsoft.Data.Sqlite's default BEGIN IMMEDIATE: an immediate transaction takes the write
        // lock, so every write landing while a day's results were being read waited for it (and the driver retries a
        // locked write only every 150 ms — a range clear of 425 chips, each followed by a results read, took over a
        // minute). Read-only, deferred still pins one snapshot from its first read under WAL and blocks no writer.
        await db.Database.OpenConnectionAsync(cancellationToken);
        await using var tx = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
        await db.Database.UseTransactionAsync(tx, cancellationToken);

        // Sort orders below mirror the individual per-table readers, so a caller switching to the
        // snapshot sees exactly the ordering it had before.
        var links = await db.ParticipantDays.AsNoTracking()
            .Where(p => p.EventDayId == dayId).OrderBy(p => p.Order).ToListAsync(cancellationToken);
        var participants = await db.Participants.AsNoTracking()
            .OrderBy(p => p.FullName).ToListAsync(cancellationToken);
        var groups = await db.Groups.AsNoTracking()
            .OrderBy(g => g.Name).ToListAsync(cancellationToken);
        var groupDaySettings = await db.GroupDaySettings.AsNoTracking()
            .Where(s => s.EventDayId == dayId).OrderBy(s => s.Order).ToListAsync(cancellationToken);
        var controlPoints = await db.ControlPoints.AsNoTracking()
            .Where(cp => cp.EventDayId == dayId).OrderBy(cp => cp.Order).ToListAsync(cancellationToken);
        var regions = await db.Regions.AsNoTracking()
            .OrderBy(r => r.Name).ToListAsync(cancellationToken);
        var clubs = await db.Clubs.AsNoTracking()
            .OrderBy(c => c.Name).ToListAsync(cancellationToken);
        var dusshes = await db.Dusshes.AsNoTracking()
            .OrderBy(d => d.Name).ToListAsync(cancellationToken);
        var days = await db.Days.AsNoTracking()
            .OrderBy(d => d.Number).ToListAsync(cancellationToken);
        var info = await db.Competition.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        // Read-outs and scatter variants feed the day's result computation, which must see the same rows as
        // the links above (a read-out landing between two separate reads would otherwise mix snapshots).
        var readouts = await db.FinishReadouts.AsNoTracking()
            .Where(r => r.EventDayId == dayId).OrderBy(r => r.Order).ToListAsync(cancellationToken);
        var scatterVariants = await db.GroupCourseVariants.AsNoTracking()
            .Where(v => v.EventDayId == dayId).OrderBy(v => v.Order).ToListAsync(cancellationToken);
        var disciplineSettings = await db.PluginSettings.AsNoTracking()
            .Where(s => s.EventDayId == dayId || s.EventDayId == null).ToListAsync(cancellationToken);
        // Additional-field values feed the discipline rules (ParticipantView.Field, e.g. «Стать» — a system field, read
        // from the participants themselves).
        var fieldValues = SystemFieldValues.With(
            await db.ParticipantFieldValues.AsNoTracking().ToListAsync(cancellationToken), participants);
        var relayTeams = OrderTeams(await db.Teams.AsNoTracking()
            .Where(t => t.EventDayId == dayId).ToListAsync(cancellationToken));
        var legCourses = await db.LegCourseAssignments.AsNoTracking()
            .Where(a => a.EventDayId == dayId).ToListAsync(cancellationToken);
        var teamRankings = await db.TeamRankings.AsNoTracking()
            .Where(r => r.EventDayId == dayId).OrderBy(r => r.Order).ToListAsync(cancellationToken);
        var teamRankingGroups = await db.TeamRankingGroups.AsNoTracking()
            .Where(r => r.EventDayId == dayId).ToListAsync(cancellationToken);

        return new EventDaySnapshot
        {
            TeamRankings = teamRankings,
            TeamRankingGroups = teamRankingGroups,
            FinishReadouts = readouts,
            CourseVariants = scatterVariants,
            DisciplineSettings = disciplineSettings,
            FieldValues = fieldValues,
            Teams = relayTeams,
            LegCourseAssignments = legCourses,
            Links = links,
            Participants = participants,
            Groups = groups,
            GroupDaySettings = groupDaySettings,
            ControlPoints = controlPoints,
            Regions = regions,
            Clubs = clubs,
            Dusshes = dusshes,
            Days = days,
            Info = info
        };
    }

    public async Task<IReadOnlyList<ParticipantDay>> GetAllParticipantDaysAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.ParticipantDays
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    public async Task<int> CountParticipantDaysForParticipantAsync(string eventFolderPath, Guid participantId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.ParticipantDays.CountAsync(p => p.ParticipantId == participantId, cancellationToken);
    }

    public async Task AddParticipantDayAsync(string eventFolderPath, ParticipantDay link, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.ParticipantDays.Add(link);
        await FillSexFromGroupAsync(db, link.ParticipantId, link.GroupId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    // A blank «Стать» is filled from the group the participant is put into (a men's / women's group gives it), in the
    // same SaveChanges as the group change: the group's write is the one the user made, and the participant's row save
    // never writes the sex, so nothing pending can overwrite it.
    private static async Task FillSexFromGroupAsync(EventDbContext db, Guid participantId, Guid? groupId, CancellationToken cancellationToken)
    {
        if (groupId is not { } id)
            return;
        var participant = await db.Participants.FirstOrDefaultAsync(p => p.Id == participantId, cancellationToken);
        if (participant is null || participant.Sex is not null)
            return;
        var name = await db.Groups.Where(g => g.Id == id).Select(g => g.Name).FirstOrDefaultAsync(cancellationToken);
        if (SexRules.OfGroup(name) is { } sex)
            participant.Sex = sex;
    }

    public async Task UpdateParticipantDayAsync(string eventFolderPath, ParticipantDay link, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ParticipantDays.FirstOrDefaultAsync(p => p.Id == link.Id, cancellationToken);
        if (existing is null)
            return;

        if (existing.GroupId != link.GroupId)
            await FillSexFromGroupAsync(db, existing.ParticipantId, link.GroupId, cancellationToken);
        existing.Order = link.Order;
        existing.GroupId = link.GroupId;
        existing.Chip = link.Chip;
        existing.StartTime = link.StartTime;
        existing.OutOfCompetition = link.OutOfCompetition;
        // NOTE: ResultStatusOverride and Bonus are deliberately NOT copied — each has its own writer
        // (SetParticipantDayResultStatusAsync / SetParticipantDayBonusAsync) so this debounced row save
        // can't wipe the judge override or the points correction.
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetParticipantDayStartTimeAsync(string eventFolderPath, Guid linkId, TimeSpan? startTime, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ParticipantDays.FirstOrDefaultAsync(p => p.Id == linkId, cancellationToken);
        if (existing is null)
            return;

        existing.StartTime = startTime;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetParticipantDayOutOfCompetitionAsync(string eventFolderPath, Guid linkId, bool outOfCompetition, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ParticipantDays.FirstOrDefaultAsync(p => p.Id == linkId, cancellationToken);
        if (existing is null)
            return;

        existing.OutOfCompetition = outOfCompetition;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetParticipantDayResultStatusAsync(string eventFolderPath, Guid linkId, FinishStatus? status, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ParticipantDays.FirstOrDefaultAsync(p => p.Id == linkId, cancellationToken);
        if (existing is null)
            return;

        // The sole writer of the override column (UpdateParticipantDayAsync leaves it untouched).
        existing.ResultStatusOverride = status;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetParticipantDayBonusAsync(string eventFolderPath, Guid linkId, int? bonus, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ParticipantDays.FirstOrDefaultAsync(p => p.Id == linkId, cancellationToken);
        if (existing is null)
            return;

        // The sole writer of the bonus column (UpdateParticipantDayAsync leaves it untouched), so the
        // debounced row save can't wipe a points correction set here.
        existing.Bonus = bonus;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetParticipantDayPaymentAsync(string eventFolderPath, Guid linkId, string payment, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ParticipantDays.FirstOrDefaultAsync(p => p.Id == linkId, cancellationToken);
        if (existing is null)
            return;

        // The sole writer of the per-day payment column (UpdateParticipantDayAsync leaves it untouched).
        existing.Payment = (payment ?? string.Empty).Trim();
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetParticipantDayRaisedFeeAsync(string eventFolderPath, Guid linkId, bool paysRaisedFee, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ParticipantDays.FirstOrDefaultAsync(p => p.Id == linkId, cancellationToken);
        if (existing is null)
            return;

        // The sole writer of the per-day raised-fee column (UpdateParticipantDayAsync leaves it untouched).
        existing.PaysRaisedFee = paysRaisedFee;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetPaymentPerDayAsync(
        string eventFolderPath,
        bool paymentPerDay,
        IReadOnlyDictionary<Guid, string> participantPayments,
        IReadOnlyDictionary<Guid, string> dayPayments,
        IReadOnlyDictionary<Guid, bool> participantRaisedFees,
        IReadOnlyDictionary<Guid, bool> dayRaisedFees,
        CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var info = await db.Competition.FirstOrDefaultAsync(cancellationToken);
        if (info is not null)
            info.PaymentPerDay = paymentPerDay;

        // The mode switch rewrites the raised-fee flag on the side it moves TO and clears the side it
        // moves away from, so the two never disagree about who pays the raised fee.
        if (participantPayments.Count > 0 || participantRaisedFees.Count > 0 || !paymentPerDay)
        {
            foreach (var participant in await db.Participants.ToListAsync(cancellationToken))
            {
                if (participantPayments.TryGetValue(participant.Id, out var value))
                    participant.Payment = value;
                if (paymentPerDay)
                    participant.PaysRaisedFee = false;
                else
                    participant.PaysRaisedFee = participantRaisedFees.TryGetValue(participant.Id, out var raised) && raised;
            }
        }

        if (dayPayments.Count > 0 || dayRaisedFees.Count > 0 || paymentPerDay)
        {
            foreach (var link in await db.ParticipantDays.ToListAsync(cancellationToken))
            {
                if (dayPayments.TryGetValue(link.Id, out var value))
                    link.Payment = value;
                if (paymentPerDay)
                    link.PaysRaisedFee = dayRaisedFees.TryGetValue(link.Id, out var raised) && raised;
                else
                    link.PaysRaisedFee = false;
            }
        }

        // One SaveChanges = one transaction, so the flag and the migrated values always move together.
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> SetParticipantDayChipsBatchAsync(
        string eventFolderPath,
        IReadOnlyList<(Guid ParticipantId, Guid DayId, string Chip)> assignments,
        CancellationToken cancellationToken = default)
    {
        if (assignments.Count == 0)
            return 0;

        await using var db = EventDbContextFactory.Create(eventFolderPath);

        // Load only the links on the touched days (tracked), then map each assignment to its link and set
        // the chip in memory. A single SaveChanges at the end commits the whole batch in one transaction.
        var dayIds = assignments.Select(a => a.DayId).Distinct().ToList();
        var links = await db.ParticipantDays
            .Where(p => dayIds.Contains(p.EventDayId))
            .ToListAsync(cancellationToken);
        var byKey = links.ToDictionary(l => (l.ParticipantId, l.EventDayId));

        var updated = 0;
        foreach (var (participantId, dayId, chip) in assignments)
        {
            if (!byKey.TryGetValue((participantId, dayId), out var link))
                continue;
            link.Chip = ChipText.Clean(chip);
            updated++;
        }

        if (updated > 0)
            await db.SaveChangesAsync(cancellationToken);
        return updated;
    }

    public async Task<CopyParticipantsResult> CopyParticipantsBetweenDaysAsync(
        string eventFolderPath,
        CopyParticipantsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.SourceDayId == request.TargetDayId)
            return new CopyParticipantsResult(0, 0, 0, 0);

        await using var db = EventDbContextFactory.Create(eventFolderPath);

        // Everything is read up front and written with one SaveChanges at the end, so a copy either
        // lands whole or not at all.
        var source = await db.ParticipantDays
            .Where(p => p.EventDayId == request.SourceDayId)
            .OrderBy(p => p.Order)
            .ToListAsync(cancellationToken);
        if (source.Count == 0)
            return new CopyParticipantsResult(0, 0, 0, 0);

        var target = await db.ParticipantDays
            .Where(p => p.EventDayId == request.TargetDayId)
            .ToListAsync(cancellationToken);

        // Who is already there stays untouched; a copy never overwrites an existing day record.
        var present = target.Select(p => p.ParticipantId).ToHashSet();

        // Chips must stay unique per day, so the numbers already in use on the target day block a copy
        // of that same number; each chip we hand out joins the set so two source rows can't collide either.
        var chipsInUse = target
            .Select(p => (p.Chip ?? string.Empty).Trim())
            .Where(c => c.Length > 0)
            .ToHashSet(TextKey.Comparer);

        // The groups already on the target day. A copied member's group that is missing here gets its own
        // GroupDaySettings row (blank course fields) so the group genuinely runs on the target day.
        var targetGroupSettings = await db.GroupDaySettings
            .Where(g => g.EventDayId == request.TargetDayId)
            .ToListAsync(cancellationToken);
        var groupsOnTarget = targetGroupSettings.Select(g => g.GroupId).ToHashSet();
        var nextGroupOrder = targetGroupSettings.Count == 0 ? 1 : targetGroupSettings.Max(g => g.Order) + 1;

        var nextOrder = target.Count == 0 ? 1 : target.Max(p => p.Order) + 1;
        var options = request.Options;

        var copied = 0;
        var alreadyPresent = 0;
        var groupsCreated = 0;
        var chipsSkipped = 0;

        foreach (var link in source)
        {
            if (present.Contains(link.ParticipantId))
            {
                alreadyPresent++;
                continue;
            }

            // Bring the group onto the target day when it isn't there yet. The group itself is
            // competition-level, so nothing needs creating at that level — only its day membership.
            if (link.GroupId is { } groupId && groupsOnTarget.Add(groupId))
            {
                db.GroupDaySettings.Add(new GroupDaySettings
                {
                    EventDayId = request.TargetDayId,
                    GroupId = groupId,
                    Order = nextGroupOrder++
                });
                groupsCreated++;
            }

            var chip = string.Empty;
            if (options.Chip)
            {
                var candidate = (link.Chip ?? string.Empty).Trim();
                if (candidate.Length > 0)
                {
                    if (chipsInUse.Add(candidate))
                        chip = candidate;
                    else
                        chipsSkipped++;
                }
            }

            db.ParticipantDays.Add(new ParticipantDay
            {
                EventDayId = request.TargetDayId,
                ParticipantId = link.ParticipantId,
                Order = nextOrder++,
                GroupId = link.GroupId,
                Chip = chip,
                // «Оплата» is one concept to the user: the note and the raised-fee flag travel together.
                Payment = options.Payment ? link.Payment ?? string.Empty : string.Empty,
                PaysRaisedFee = options.Payment && link.PaysRaisedFee,
                StartTime = options.StartTime ? link.StartTime : null,
                OutOfCompetition = options.OutOfCompetition && link.OutOfCompetition
            });
            present.Add(link.ParticipantId);
            copied++;
        }

        // A copied participant with no «Стать» gets the one their group gives (the same rule as any group change).
        if (copied > 0)
        {
            var copiedIds = db.ParticipantDays.Local
                .Where(l => l.EventDayId == request.TargetDayId && db.Entry(l).State == EntityState.Added)
                .Select(l => (l.ParticipantId, l.GroupId))
                .ToList();
            var ids = copiedIds.Select(c => c.ParticipantId).ToHashSet();
            var blanks = await db.Participants.Where(p => ids.Contains(p.Id) && p.Sex == null).ToListAsync(cancellationToken);
            if (blanks.Count > 0)
            {
                var groupNames = await db.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.Name, cancellationToken);
                var groupOf = copiedIds.ToDictionary(c => c.ParticipantId, c => c.GroupId);
                foreach (var participant in blanks)
                    if (groupOf.GetValueOrDefault(participant.Id) is { } gid
                        && SexRules.OfGroup(groupNames.GetValueOrDefault(gid)) is { } sex)
                        participant.Sex = sex;
            }
        }

        if (copied > 0 || groupsCreated > 0)
            await db.SaveChangesAsync(cancellationToken);

        return new CopyParticipantsResult(copied, alreadyPresent, groupsCreated, chipsSkipped);
    }

    public async Task<int> SetParticipantDayStartTimesBatchAsync(
        string eventFolderPath,
        IReadOnlyList<DrawStartAssignment> assignments,
        CancellationToken cancellationToken = default)
    {
        if (assignments.Count == 0)
            return 0;

        await using var db = EventDbContextFactory.Create(eventFolderPath);

        // Load the touched links (tracked) by id, set their start time in memory, then one SaveChanges
        // commits the whole draw in a single transaction.
        var ids = assignments.Select(a => a.LinkId).Distinct().ToList();
        var links = await db.ParticipantDays
            .Where(p => ids.Contains(p.Id))
            .ToListAsync(cancellationToken);
        var byId = links.ToDictionary(l => l.Id);

        var updated = 0;
        foreach (var a in assignments)
        {
            if (!byId.TryGetValue(a.LinkId, out var link))
                continue;
            link.StartTime = a.StartTime;
            if (!a.KeepGap)
                link.HandicapGap = a.HandicapGap;
            updated++;
        }

        if (updated > 0)
            await db.SaveChangesAsync(cancellationToken);
        return updated;
    }

    public async Task<int> SetParticipantNumbersBatchAsync(
        string eventFolderPath,
        IReadOnlyList<(Guid ParticipantId, string Number)> assignments,
        CancellationToken cancellationToken = default)
    {
        if (assignments.Count == 0)
            return 0;

        await using var db = EventDbContextFactory.Create(eventFolderPath);

        // Load only the touched participants (tracked), set each number in memory, then one SaveChanges
        // commits the whole assignment in a single transaction — no overlapping per-row writes to drop.
        var ids = assignments.Select(a => a.ParticipantId).Distinct().ToList();
        var participants = await db.Participants
            .Where(p => ids.Contains(p.Id))
            .ToListAsync(cancellationToken);
        var byId = participants.ToDictionary(p => p.Id);

        var updated = 0;
        foreach (var (participantId, number) in assignments)
        {
            if (!byId.TryGetValue(participantId, out var participant))
                continue;
            participant.Number = (number ?? string.Empty).Trim();
            updated++;
        }

        if (updated > 0)
            await db.SaveChangesAsync(cancellationToken);
        return updated;
    }

    public async Task DeleteParticipantDayAsync(string eventFolderPath, Guid linkId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ParticipantDays.FirstOrDefaultAsync(p => p.Id == linkId, cancellationToken);
        if (existing is null)
            return;

        db.ParticipantDays.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<FinishReadout>> GetFinishReadoutsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // Order is a stable, unique-per-day sequence; we never sort by the DateTimeOffset read times
        // (SQLite can't ORDER BY a DateTimeOffset column).
        return await db.FinishReadouts
            .AsNoTracking()
            .Where(r => r.EventDayId == dayId)
            .OrderBy(r => r.Order)
            .ToListAsync(cancellationToken);
    }

    public async Task AddFinishReadoutsAsync(string eventFolderPath, IReadOnlyList<FinishReadout> readouts, CancellationToken cancellationToken = default)
    {
        if (readouts.Count == 0)
            return;
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.FinishReadouts.AddRange(readouts);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateFinishReadoutAsync(string eventFolderPath, FinishReadout readout, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var existing = await db.FinishReadouts.FirstOrDefaultAsync(r => r.Id == readout.Id, cancellationToken);
        if (existing is null)
            return;

        existing.ChipNumber = readout.ChipNumber;
        existing.StartTime = readout.StartTime;
        existing.FinishTime = readout.FinishTime;
        existing.Punches = readout.Punches;
        existing.PunchTimes = readout.PunchTimes;
        existing.ManualStatus = readout.ManualStatus;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> DeleteFinishReadoutsForDayAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.FinishReadouts
            .Where(r => r.EventDayId == dayId)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ChipPriceOverride>> GetChipPriceOverridesAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.ChipPriceOverrides
            .AsNoTracking()
            .OrderBy(o => o.Note)
            .ToListAsync(cancellationToken);
    }

    public async Task AddChipPriceOverrideAsync(string eventFolderPath, ChipPriceOverride priceOverride, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.ChipPriceOverrides.Add(priceOverride);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateChipPriceOverrideAsync(string eventFolderPath, ChipPriceOverride priceOverride, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ChipPriceOverrides.FirstOrDefaultAsync(o => o.Id == priceOverride.Id, cancellationToken);
        if (existing is null)
            return;

        existing.Note = priceOverride.Note;
        existing.PricePerDay = priceOverride.PricePerDay;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteChipPriceOverrideAsync(string eventFolderPath, Guid overrideId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.ChipPriceOverrides.FirstOrDefaultAsync(o => o.Id == overrideId, cancellationToken);
        if (existing is null)
            return;

        db.ChipPriceOverrides.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The default name of the seeded, non-deletable FSOU-member discount (uk-UA, the app
    /// default language). It is user-editable afterwards; the <see cref="EntryFeeDiscount.IsFsouMemberDiscount"/>
    /// flag — not the name — is what marks it.</summary>
    private const string FsouMemberDiscountName = "Знижка членам ФСОУ";

    public async Task<IReadOnlyList<EntryFeeDiscount>> GetEntryFeeDiscountsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        // Ensure the always-present FSOU-member discount exists exactly once before returning the list,
        // so every competition has it (0 % by default) without a separate seeding step.
        var hasFsou = await db.EntryFeeDiscounts.AnyAsync(d => d.IsFsouMemberDiscount, cancellationToken);
        if (!hasFsou)
        {
            db.EntryFeeDiscounts.Add(new EntryFeeDiscount
            {
                Name = FsouMemberDiscountName,
                Percent = 0,
                IsFsouMemberDiscount = true
            });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // A concurrent load (e.g. two pages opening at once) won the race and inserted the
                // FSOU-member row first; the filtered unique index rejected ours. That is fine — the
                // row exists, so re-load the list below without it.
                db.ChangeTracker.Clear();
            }
        }

        // The FSOU-member discount sorts first; the rest by name. Done client-side after the query so
        // the ordering rule (flag first) stays simple.
        var all = await db.EntryFeeDiscounts.AsNoTracking().ToListAsync(cancellationToken);
        return all
            .OrderByDescending(d => d.IsFsouMemberDiscount)
            .ThenBy(d => d.Name)
            .ToList();
    }

    public async Task AddEntryFeeDiscountAsync(string eventFolderPath, EntryFeeDiscount discount, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        db.EntryFeeDiscounts.Add(discount);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateEntryFeeDiscountAsync(string eventFolderPath, EntryFeeDiscount discount, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.EntryFeeDiscounts.FirstOrDefaultAsync(d => d.Id == discount.Id, cancellationToken);
        if (existing is null)
            return;

        existing.Name = discount.Name;
        existing.Percent = discount.Percent;
        existing.AppliesToChipRental = discount.AppliesToChipRental;
        // IsFsouMemberDiscount is intrinsic to the seeded row and never toggled by an edit, so it
        // is deliberately not copied here.
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteEntryFeeDiscountAsync(string eventFolderPath, Guid discountId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);

        var existing = await db.EntryFeeDiscounts.FirstOrDefaultAsync(d => d.Id == discountId, cancellationToken);
        if (existing is null)
            return;

        // The FSOU-member discount is permanent — never delete it (the UI also hides its delete button).
        if (existing.IsFsouMemberDiscount)
            return;

        // Drop the participant↔discount links for this discount, then the discount itself (tracked, so the undo
        // journal sees every link).
        db.ParticipantDiscounts.RemoveRange(await db.ParticipantDiscounts
            .Where(p => p.DiscountId == discountId)
            .ToListAsync(cancellationToken));
        db.EntryFeeDiscounts.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<string?> GetResultProtocolJsonAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.ResultProtocolSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.EventDayId == dayId, cancellationToken);
        return row?.Json;
    }

    public async Task SaveResultProtocolJsonAsync(string eventFolderPath, Guid dayId, string json, CancellationToken cancellationToken = default)
    {
        // Auto-save fires fire-and-forget on every edit, so two saves for the same day can run concurrently:
        // both read no row and both INSERT, which trips the (EventDayId) unique index. Retry once as an update
        // if the concurrent insert won the race.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.ResultProtocolSettings.FirstOrDefaultAsync(r => r.EventDayId == dayId, cancellationToken);
            if (row is null)
            {
                row = new ResultProtocolSettingsRow { EventDayId = dayId, Json = json };
                db.ResultProtocolSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetStartProtocolJsonAsync(string eventFolderPath, Guid dayId, StartProtocolKind kind, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.StartProtocolSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.EventDayId == dayId && r.Kind == kind, cancellationToken);
        return row?.Json;
    }

    public async Task SaveStartProtocolJsonAsync(string eventFolderPath, Guid dayId, StartProtocolKind kind, string json, CancellationToken cancellationToken = default)
    {
        // See SaveResultProtocolJsonAsync: concurrent auto-saves race on the (EventDayId, Kind) unique index.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.StartProtocolSettings.FirstOrDefaultAsync(r => r.EventDayId == dayId && r.Kind == kind, cancellationToken);
            if (row is null)
            {
                row = new StartProtocolSettingsRow { EventDayId = dayId, Kind = kind, Json = json };
                db.StartProtocolSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetDrawSettingsJsonAsync(string eventFolderPath, Guid dayId, DrawSettingsKind kind, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.DrawSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.EventDayId == dayId && r.Kind == kind, cancellationToken);
        return row?.Json;
    }

    public async Task SaveDrawSettingsJsonAsync(string eventFolderPath, Guid dayId, DrawSettingsKind kind, string json, CancellationToken cancellationToken = default)
    {
        // See SaveResultProtocolJsonAsync: concurrent auto-saves race on the (EventDayId, Kind) unique index.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.DrawSettings.FirstOrDefaultAsync(r => r.EventDayId == dayId && r.Kind == kind, cancellationToken);
            if (row is null)
            {
                row = new DrawSettingsRow { EventDayId = dayId, Kind = kind, Json = json };
                db.DrawSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetTeamStandingsJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.TeamStandingsSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        return row?.Json;
    }

    public async Task SaveTeamStandingsJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default)
    {
        // Single competition-level row (Id = 1), the summary protocol's way.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.TeamStandingsSettings.FirstOrDefaultAsync(cancellationToken);
            if (row is null)
                db.TeamStandingsSettings.Add(new TeamStandingsSettingsRow { Id = 1, Json = json });
            else
                row.Json = json;
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetSummaryProtocolJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.SummaryProtocolSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        return row?.Json;
    }

    public async Task SaveSummaryProtocolJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default)
    {
        // Single competition-level row (Id = 1). Concurrent auto-saves race on the primary key, so use the same
        // read-then-insert-or-update retry the per-day templates use.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.SummaryProtocolSettings.FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                row = new SummaryProtocolSettingsRow { Id = 1, Json = json };
                db.SummaryProtocolSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetStatementJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.StatementSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        return row?.Json;
    }

    public async Task SaveStatementJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default)
    {
        // Single competition-level row (Id = 1). Concurrent auto-saves race on the primary key, so use the same
        // read-then-insert-or-update retry the summary-protocol template uses.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.StatementSettings.FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                row = new StatementSettingsRow { Id = 1, Json = json };
                db.StatementSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetChipScanJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.ChipScanSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        return row?.Json;
    }

    public async Task SaveChipScanJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default)
    {
        // Single competition-level row (Id = 1), same read-then-insert-or-update retry as the statement template.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.ChipScanSettings.FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                row = new ChipScanSettingsRow { Id = 1, Json = json };
                db.ChipScanSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetIofExportJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.IofExportSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        return row?.Json;
    }

    public async Task SaveIofExportJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default)
    {
        // Single competition-level row (Id = 1), same read-then-insert-or-update retry as the chip-scan set-up.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.IofExportSettings.FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                row = new IofExportSettingsRow { Id = 1, Json = json };
                db.IofExportSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetOnlinePublishJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.OnlinePublishSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        return row?.Json;
    }

    public async Task SaveOnlinePublishJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default)
    {
        // Single competition-level row (Id = 1); same read-then-insert-or-update retry as the protocol templates.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.OnlinePublishSettings.FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                row = new OnlinePublishSettingsRow { Id = 1, Json = json };
                db.OnlinePublishSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetMopJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.MopSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        return row?.Json;
    }

    public async Task SaveMopJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default)
    {
        // Single competition-level row (Id = 1), the same read-then-insert-or-update retry as the other settings rows.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.MopSettings.FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                row = new MopSettingsRow { Id = 1, Json = json };
                db.MopSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<IReadOnlyList<PluginSettingsRow>> GetDisciplineSettingsAsync(
        string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.PluginSettings.AsNoTracking().ToListAsync(cancellationToken);
    }

    public async Task SaveDisciplineSettingsAsync(
        string eventFolderPath, Guid? dayId, DisciplineId disciplineId, string json, CancellationToken cancellationToken = default)
    {
        // One row per (day, discipline); the same read-then-insert-or-update retry as the protocol templates.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.PluginSettings
                .FirstOrDefaultAsync(r => r.EventDayId == dayId && r.DisciplineId == disciplineId, cancellationToken);
            if (row is null)
                db.PluginSettings.Add(new PluginSettingsRow { EventDayId = dayId, DisciplineId = disciplineId, Json = json });
            else
                row.Json = json;
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<IReadOnlyList<CustomFieldDef>> GetCustomFieldDefsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var fields = await db.CustomFields.AsNoTracking().ToListAsync(cancellationToken);
        // The system fields («Стать», «№ команди», «ФСТ») are participant columns, listed as fields first; a stored row
        // with one of their keys (none after the migrations ParticipantSexAndTeamNumber / ParticipantSportsSociety) is not shown.
        return CustomField.SystemFields.Select(f => f.ToDef())
            .Concat(fields.Where(f => !CustomField.IsSystemKey(f.Key))
                .OrderBy(f => f.Order).ThenBy(f => f.Label, StringComparer.CurrentCultureIgnoreCase))
            .ToList();
    }

    public async Task<bool> AddCustomFieldDefAsync(string eventFolderPath, CustomFieldDef field, CancellationToken cancellationToken = default)
    {
        if (CustomField.IsSystemKey(field.Key))
            return false;
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        if (await db.CustomFields.AnyAsync(f => f.Key == field.Key, cancellationToken))
            return false;
        db.CustomFields.Add(field);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Another instance added the same key in between (plugin fields are ensured from several places).
            return false;
        }
    }

    public async Task UpdateCustomFieldDefAsync(string eventFolderPath, CustomFieldDef field, CancellationToken cancellationToken = default)
    {
        if (CustomField.IsSystemKey(field.Key))
            return;
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var existing = await db.CustomFields.FirstOrDefaultAsync(f => f.Key == field.Key, cancellationToken);
        if (existing is null)
            return;
        existing.Label = field.Label;
        existing.Kind = field.Kind;
        existing.OptionsJson = field.OptionsJson;
        existing.Order = field.Order;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteCustomFieldDefAsync(string eventFolderPath, string key, CancellationToken cancellationToken = default)
    {
        if (CustomField.IsSystemKey(key))
            return;
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // Tracked deletes (not ExecuteDelete), so the undo journal sees the field and every value; one SaveChanges.
        db.ParticipantFieldValues.RemoveRange(await db.ParticipantFieldValues
            .Where(v => v.Key == key)
            .ToListAsync(cancellationToken));
        db.CustomFields.RemoveRange(await db.CustomFields
            .Where(f => f.Key == key)
            .ToListAsync(cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ParticipantFieldValue>> GetParticipantFieldValuesAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var stored = await db.ParticipantFieldValues.AsNoTracking().ToListAsync(cancellationToken);
        var participants = await db.Participants.AsNoTracking()
            .Where(p => p.Sex != null || p.ScoringTeamNumber != null || p.SportsSociety != "")
            .ToListAsync(cancellationToken);
        return SystemFieldValues.With(stored, participants);
    }

    public async Task SetParticipantFieldValueAsync(
        string eventFolderPath, Guid participantId, string key, string value, CancellationToken cancellationToken = default)
    {
        if (CustomField.IsSystemKey(key))
        {
            await SetSystemFieldValueAsync(eventFolderPath, participantId, key, value, cancellationToken);
            return;
        }
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.ParticipantFieldValues
                .FirstOrDefaultAsync(v => v.ParticipantId == participantId && v.Key == key, cancellationToken);
            if (string.IsNullOrWhiteSpace(value))
            {
                if (row is not null)
                    db.ParticipantFieldValues.Remove(row);
            }
            else if (row is null)
            {
                db.ParticipantFieldValues.Add(new ParticipantFieldValue { ParticipantId = participantId, Key = key, Value = value });
            }
            else
            {
                row.Value = value;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    // A system field's value goes to its participant column: «Стать» by any of its spellings (SexRules.Parse), «№ команди»
    // as a positive whole number, «ФСТ» as written. Blank clears it; a value the column cannot hold leaves the stored one.
    private static async Task SetSystemFieldValueAsync(
        string eventFolderPath, Guid participantId, string key, string value, CancellationToken cancellationToken)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var participant = await db.Participants.FirstOrDefaultAsync(p => p.Id == participantId, cancellationToken);
        if (participant is null)
            return;
        var blank = string.IsNullOrWhiteSpace(value);
        if (string.Equals(key, CustomField.SexKey, StringComparison.OrdinalIgnoreCase))
        {
            if (blank)
                participant.Sex = null;
            else if (SexRules.Parse(value) is { } sex)
                participant.Sex = sex;
        }
        else if (string.Equals(key, CustomField.SportsSocietyKey, StringComparison.OrdinalIgnoreCase))
        {
            participant.SportsSociety = blank ? string.Empty : value.Trim();
        }
        else
        {
            if (blank)
                participant.ScoringTeamNumber = null;
            else if (CustomField.ParseTeamNumber(value) is { } number)
                participant.ScoringTeamNumber = number;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> FillParticipantSexFromGroupsAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // Tracked updates (not ExecuteUpdate), so the whole fill is one undoable step.
        var blanks = await db.Participants.Where(p => p.Sex == null).ToListAsync(cancellationToken);
        if (blanks.Count == 0)
            return 0;
        var groupNames = await db.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.Name, cancellationToken);
        var dayNumbers = await db.Days.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Number, cancellationToken);
        var ids = blanks.Select(p => p.Id).ToHashSet();
        // The group of the participant's first day (by day number) that has a group.
        var firstGroup = (await db.ParticipantDays.AsNoTracking()
                .Where(l => ids.Contains(l.ParticipantId) && l.GroupId != null)
                .ToListAsync(cancellationToken))
            .GroupBy(l => l.ParticipantId)
            .ToDictionary(g => g.Key, g => g.OrderBy(l => dayNumbers.GetValueOrDefault(l.EventDayId, int.MaxValue)).First().GroupId!.Value);
        var filled = 0;
        foreach (var participant in blanks)
        {
            if (firstGroup.TryGetValue(participant.Id, out var groupId)
                && SexRules.OfGroup(groupNames.GetValueOrDefault(groupId)) is { } sex)
            {
                participant.Sex = sex;
                filled++;
            }
        }
        if (filled > 0)
            await db.SaveChangesAsync(cancellationToken);
        return filled;
    }

    public async Task<string?> GetImportMappingJsonAsync(string eventFolderPath, string headerSetHash, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        return await db.ImportMappings.AsNoTracking()
            .Where(r => r.HeaderSetHash == headerSetHash)
            .Select(r => r.Json)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task SaveImportMappingJsonAsync(
        string eventFolderPath, string headerSetHash, string json, CancellationToken cancellationToken = default)
    {
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.ImportMappings.FirstOrDefaultAsync(r => r.HeaderSetHash == headerSetHash, cancellationToken);
            if (row is null)
                db.ImportMappings.Add(new ImportMappingRow { HeaderSetHash = headerSetHash, Json = json });
            else
                row.Json = json;
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    public async Task<string?> GetMonitorJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default)
    {
        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var row = await db.MonitorSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        return row?.Json;
    }

    public async Task SaveMonitorJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default)
    {
        // Single competition-level row (Id = 1); same read-then-insert-or-update retry as the protocol templates.
        await UpsertWithUniqueRetryAsync(eventFolderPath, async db =>
        {
            var row = await db.MonitorSettings.FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                row = new MonitorSettingsRow { Id = 1, Json = json };
                db.MonitorSettings.Add(row);
            }
            else
            {
                row.Json = json;
            }
            await db.SaveChangesAsync(cancellationToken);
        });
    }

    // Runs a read-then-insert-or-update against a fresh context, retrying once on a SQLite UNIQUE violation:
    // when two callers race, the loser's INSERT fails, so the retry re-reads (now seeing the winner's row) and
    // updates instead. Each attempt gets its own context so the failed change tracker is discarded.
    private static async Task UpsertWithUniqueRetryAsync(string eventFolderPath, Func<EventDbContext, Task> upsert)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var db = EventDbContextFactory.Create(eventFolderPath);
            try
            {
                await upsert(db);
                return;
            }
            catch (DbUpdateException ex) when (attempt == 0 && IsUniqueViolation(ex))
            {
                // Lost the insert race; loop to re-read and update.
            }
        }
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 };

    public async Task<ParticipantImportResult> ImportParticipantsBatchAsync(
        string eventFolderPath,
        UofParticipantData data,
        bool clearFirst,
        int daysCreated,
        ParticipantImportScope scope,
        IProgress<ImportProgress>? progress,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<int>? relayDayNumbers = null,
        IReadOnlyCollection<RelayGroupDay>? relayGroupsToMark = null,
        IReadOnlyCollection<RelayGroupDay>? teamGroupDays = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(scope);

        var currentDayOnly = scope.Mode == ParticipantImportMode.CurrentDayOnly;

        await using var db = EventDbContextFactory.Create(eventFolderPath);
        // One transaction for the whole import: the roster write and the relay legs assigned after it (which need
        // their own saves so the unique (team, leg) index never sees a transient duplicate).
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        progress?.Report(ImportProgress.Counted(ImportStage.Parsed, 0, data.Participants.Count));

        // 1. Organiser: fill it from the file when present (don't clobber an existing value with blank).
        if (!string.IsNullOrWhiteSpace(data.Organisation))
        {
            var info = await db.Competition.FirstOrDefaultAsync(cancellationToken);
            if (info is not null)
                info.Organisation = data.Organisation.Trim();
        }

        // 2. Optional wipe. All-days mode clears the whole participant database so the file becomes the
        //    full roster. Current-day-only mode clears just the target day's links (the participants and
        //    their other days stay), so the file becomes that day's roster without touching other days.
        //    The relay teams go with the links (a team is the day's runners grouped — the file brings its own);
        //    the leg-course assignments by number are course data and stay.
        if (clearFirst)
        {
            if (currentDayOnly)
            {
                var targetDay = await db.Days
                    .Where(d => d.Number == scope.TargetDayNumber)
                    .Select(d => (Guid?)d.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (targetDay is { } id)
                {
                    await db.ParticipantDays.Where(l => l.EventDayId == id).ExecuteDeleteAsync(cancellationToken);
                    await db.Teams.Where(t => t.EventDayId == id).ExecuteDeleteAsync(cancellationToken);
                }
            }
            else
            {
                await db.ParticipantDays.ExecuteDeleteAsync(cancellationToken);
                await db.Teams.ExecuteDeleteAsync(cancellationToken);
                await db.ParticipantDiscounts.ExecuteDeleteAsync(cancellationToken);
                await db.ParticipantFieldValues.ExecuteDeleteAsync(cancellationToken);
                await db.Participants.ExecuteDeleteAsync(cancellationToken);
            }
            progress?.Report(ImportProgress.Of(ImportStage.Cleared));
        }

        if (daysCreated > 0)
            progress?.Report(ImportProgress.Counted(ImportStage.DaysCreated, daysCreated, 0));

        // 3. Load everything we resolve against once, up front, and track it. New rows added to these
        //    sets below are written together by the single SaveChanges at the end.
        progress?.Report(ImportProgress.Of(ImportStage.ResolvingLookups));
        var days = await db.Days.ToListAsync(cancellationToken);
        var dayByNumber = days.ToDictionary(d => d.Number);
        var regions = await db.Regions.ToListAsync(cancellationToken);
        var clubs = await db.Clubs.ToListAsync(cancellationToken);
        var dusshes = await db.Dusshes.ToListAsync(cancellationToken);
        var groups = await db.Groups.ToListAsync(cancellationToken);
        var competition = await db.Competition.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var startYear = competition?.StartDate?.Year ?? DateTimeOffset.Now.Year;
        // Where an imported payment lands: on the participant (one payment for the competition) or on each
        // day link the import touches (per-day mode).
        var paymentPerDay = competition?.PaymentPerDay ?? false;

        Guid? ResolveRegion(string name) => ResolveLookup(name, regions, n => new Region { Name = n }, db.Regions);
        Guid? ResolveClub(string name) => ResolveLookup(name, clubs, n => new Club { Name = n }, db.Clubs);
        Guid? ResolveDussh(string name) => ResolveLookup(name, dusshes, n => new Dussh { Name = n }, db.Dusshes);

        Group? ResolveGroup(string name)
        {
            var trimmed = name.Trim();
            if (trimmed.Length == 0) return null;
            // «Ч 21» in the file is the competition's «Ч21».
            var existing = GroupNameMatch.Find(groups, trimmed, g => g.Name);
            if (existing is null)
            {
                var (min, max) = Group.DeriveAgeWindow(trimmed, startYear);
                existing = new Group { Name = trimmed, MinBirthYear = min, MaxBirthYear = max, MinAgeSum = Group.DeriveMinAgeSum(trimmed) };
                db.Groups.Add(existing);
                groups.Add(existing);
            }
            return existing;
        }

        // Per-day group-attachment sets + running-order counters, seeded from existing rows so a
        // re-import continues the order rather than colliding.
        var existingSettings = await db.GroupDaySettings.ToListAsync(cancellationToken);
        var existingLinks = await db.ParticipantDays.ToListAsync(cancellationToken);
        var attachedByDay = new Dictionary<Guid, HashSet<Guid>>();
        var groupOrderByDay = new Dictionary<Guid, int>();
        var linkOrderByDay = new Dictionary<Guid, int>();
        foreach (var day in days)
        {
            var settings = existingSettings.Where(s => s.EventDayId == day.Id).ToList();
            attachedByDay[day.Id] = new HashSet<Guid>(settings.Select(s => s.GroupId));
            groupOrderByDay[day.Id] = settings.Count == 0 ? 0 : settings.Max(s => s.Order);
            var links = existingLinks.Where(l => l.EventDayId == day.Id).ToList();
            linkOrderByDay[day.Id] = links.Count == 0 ? 0 : links.Max(l => l.Order);
        }

        void EnsureGroupOnDay(Guid dayId, Guid groupId)
        {
            if (attachedByDay[dayId].Add(groupId))
            {
                db.GroupDaySettings.Add(new GroupDaySettings
                {
                    EventDayId = dayId,
                    GroupId = groupId,
                    Order = ++groupOrderByDay[dayId]
                });
            }
        }

        // Existing participants to match imported rows against, so a re-import updates in place rather
        // than duplicating. All-days mode matches by FOU code (and finds nothing after a full wipe);
        // current-day-only mode never wipes participants and matches by the chosen link field so the
        // new day's link attaches to the same person already imported from another day.
        var matchByName = scope.LinkField == ParticipantLinkField.FullName;
        var existingParticipants = (!currentDayOnly && clearFirst)
            ? new List<Participant>()
            : await db.Participants.ToListAsync(cancellationToken);

        var byFsouCode = existingParticipants
            .Where(p => !string.IsNullOrWhiteSpace(p.FsouCode))
            .GroupBy(p => p.FsouCode.Trim(), TextKey.Comparer)
            .ToDictionary(g => g.Key, g => g.First(), TextKey.Comparer);
        // Every namesake is kept: a row picks among them by birth date / year / club (ImportNameMatch), not the first.
        var byName = existingParticipants
            .Where(p => !string.IsNullOrWhiteSpace(p.FullName))
            .GroupBy(p => ParticipantNameKey.Of(p.FullName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var byId = existingParticipants.ToDictionary(p => p.Id);
        // All days: a row its FOU code does not find is the athlete of the same name and birth year (as the preview showed).
        var byPerson = currentDayOnly
            ? new Dictionary<int, Participant>()
            : ImportPersonMatch.ByNameAndYear(data.Participants, existingParticipants, clubs.ToDictionary(c => c.Id, c => c.Name));
        var linksByParticipant = existingLinks
            .GroupBy(l => l.ParticipantId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Additional fields: the competition's definitions (to normalise values, Р-18/Р-19) and the stored values,
        // tracked so the single SaveChanges below writes them with the rest of the import.
        var fieldDefs = (await db.CustomFields.AsNoTracking().ToListAsync(cancellationToken))
            .Select(CustomField.From)
            .ToDictionary(f => f.Key);
        var fieldValues = fieldDefs.Count == 0 || (!currentDayOnly && clearFirst)
            ? new Dictionary<(Guid, string), ParticipantFieldValue>()
            : (await db.ParticipantFieldValues.ToListAsync(cancellationToken))
                .ToDictionary(v => (v.ParticipantId, v.Key));

        var added = 0;
        var updated = 0;
        var processed = 0;
        var total = data.Participants.Count;
        var relayDays = relayDayNumbers is null ? new HashSet<int>() : new HashSet<int>(relayDayNumbers);
        // The rogaine group-days (by day number + the group's name key): a row's «Команда» is its team of the day there.
        var rogaineGroupDays = (teamGroupDays ?? []).Select(t => (t.DayNumber, GroupNameMatch.Key(t.GroupName))).ToHashSet();
        var rogaineRows = new List<RogaineImportRow>();
        var relayRows = new List<RelayImportRow>();
        var relayWithoutTeam = 0;

        for (var rowIndex = 0; rowIndex < data.Participants.Count; rowIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var src = data.Participants[rowIndex];

            // A row the user left out in the all-days preview: neither added nor updated.
            if (scope.ExcludedRows.Contains(rowIndex))
            {
                processed++;
                continue;
            }

            var regionId = ResolveRegion(src.Region);
            var clubId = ResolveClub(src.Club);
            var dusshId = ResolveDussh(src.Dussh);

            var code = src.FsouCode.Trim();
            Participant? participant = null;
            // The user resolved a same-name-same-group clash as "the same person": attach to that participant.
            if (currentDayOnly && scope.MergeInto.TryGetValue(rowIndex, out var mergeId)
                && byId.TryGetValue(mergeId, out var merged))
            {
                participant = merged;
                // Fill a blank FOU code from the file so the next day's import links them by code.
                if (code.Length > 0 && string.IsNullOrWhiteSpace(merged.FsouCode))
                {
                    merged.FsouCode = code;
                    byFsouCode.TryAdd(code, merged);
                }
            }
            else if (matchByName)
            {
                var nameKey = ParticipantNameKey.Of(src.FullName);
                if (nameKey.Length > 0 && byName.TryGetValue(nameKey, out var namesakes))
                    participant = ImportNameMatch.Pick(namesakes, src.BirthDate, clubId, p => p.BirthDate, p => p.ClubId);
            }
            else if (code.Length > 0 && byFsouCode.TryGetValue(code, out var matched))
            {
                participant = matched;
            }
            else if (byPerson.TryGetValue(rowIndex, out var samePerson))
            {
                participant = samePerson;
                if (code.Length > 0)
                {
                    samePerson.FsouCode = code;
                    byFsouCode.TryAdd(code, samePerson);
                }
            }

            // The payment cell may simply be absent from the file (an unmapped CSV column, a blank cell);
            // that is "no information", not "clear it", so a blank value never overwrites a stored one.
            var srcPayment = (src.Payment ?? string.Empty).Trim();
            var hasPayment = srcPayment.Length > 0;
            // «Підвищений внесок» from the file (IOF late fee) goes with the payment and, like a yes/no flag, is only set.
            var srcRaised = src.PaysRaisedFee || src.RaisedFeeDays.Count > 0;

            var isNewParticipant = participant is null;
            if (participant is null)
            {
                participant = new Participant
                {
                    FullName = src.FullName,
                    Number = ImportedNumber(src.Number) ?? string.Empty,
                    Rank = src.Rank,
                    Coach = src.Coach,
                    BirthDate = src.BirthDate,
                    RegionId = regionId,
                    ClubId = clubId,
                    DusshId = dusshId,
                    Representative = src.Representative,
                    FsouCode = code,
                    IsFsouMember = src.IsFsouMember,
                    // A brand-new athlete is fully populated, but the payment still honours the caller's
                    // "оплата" toggle (a day-scoped import that was told not to bring payments must not
                    // bring them for new people either), and in per-day mode it belongs on the day link.
                    Payment = !paymentPerDay && hasPayment && ImportsPayment(scope, currentDayOnly, isNewParticipant: true)
                        ? srcPayment
                        : string.Empty,
                    PaysRaisedFee = !paymentPerDay && srcRaised && ImportsPayment(scope, currentDayOnly, isNewParticipant: true)
                };
                db.Participants.Add(participant);
                added++;

                // Register the new participant so a later row with the same key (a second file line for
                // the same athlete) updates it rather than adding a duplicate.
                var newNameKey = ParticipantNameKey.Of(participant.FullName);
                if (newNameKey.Length > 0)
                {
                    if (byName.TryGetValue(newNameKey, out var same))
                        same.Add(participant);
                    else
                        byName[newNameKey] = [participant];
                }
                if (code.Length > 0)
                    byFsouCode.TryAdd(code, participant);
            }
            else
            {
                // All-days mode updates every participant field the file has a value for; current-day-only mode
                // only the fields the caller ticked (default: none — a day-scoped import shouldn't silently rewrite
                // an athlete's shared details across their other days). A blank value never clears a stored one —
                // a file without the column (or with an empty cell) leaves the field as it is, like Р-19.
                bool Update(ParticipantUpdateFields field) =>
                    !currentDayOnly || scope.UpdateFields.HasFlag(field);

                if (Update(ParticipantUpdateFields.FullName))
                    participant.FullName = src.FullName;
                // A number is absent in UOF files; only overwrite when the source supplies one, so re-importing UOF
                // data over a CSV-set number doesn't wipe it. (A rogaine «Команда» is the team of the day — below.)
                if (Update(ParticipantUpdateFields.Number) && ImportedNumber(src.Number) is { } number)
                    participant.Number = number;
                if (Update(ParticipantUpdateFields.Rank) && src.Rank.Length > 0)
                    participant.Rank = src.Rank;
                if (Update(ParticipantUpdateFields.Coach) && src.Coach.Length > 0)
                    participant.Coach = src.Coach;
                if (Update(ParticipantUpdateFields.BirthDate) && src.BirthDate is not null)
                    participant.BirthDate = src.BirthDate;
                if (Update(ParticipantUpdateFields.Region) && regionId is not null)
                    participant.RegionId = regionId;
                if (Update(ParticipantUpdateFields.Club) && clubId is not null)
                    participant.ClubId = clubId;
                if (Update(ParticipantUpdateFields.Dussh) && dusshId is not null)
                    participant.DusshId = dusshId;
                if (Update(ParticipantUpdateFields.Representative) && src.Representative.Length > 0)
                    participant.Representative = src.Representative;
                // A yes/no flag has no blank: the file can set the membership, never take it away.
                if (Update(ParticipantUpdateFields.IsFsouMember) && src.IsFsouMember)
                    participant.IsFsouMember = true;
                // Never wipe a stored payment with a blank cell (see srcPayment above); in per-day mode the
                // value belongs on the day link, so the participant-level column is left alone entirely. An
                // all-days re-import told not to update payments leaves the desk's value alone too.
                if (!paymentPerDay && hasPayment && Update(ParticipantUpdateFields.Payment) && ImportsPayment(scope, currentDayOnly, isNewParticipant))
                    participant.Payment = srcPayment;
                if (!paymentPerDay && srcRaised && Update(ParticipantUpdateFields.Payment) && ImportsPayment(scope, currentDayOnly, isNewParticipant))
                    participant.PaysRaisedFee = true;
                updated++;
            }

            // The system fields «Стать» / «№ команди» / «ФСТ» (participant columns): read from the file's own element (UOF
            // <Pol> / <RelayLeg> / <FST>, IOF sex) or from a mapped column (CSV «field.gender»). The same rule as an additional
            // field: a blank never clears, a day-scoped import fills a blank but does not rewrite an existing athlete's value.
            var srcSex = src.Sex ?? SexRules.Parse(src.Fields.GetValueOrDefault(CustomField.SexKey));
            var srcTeamNumber = src.ScoringTeamNumber ?? CustomField.ParseTeamNumber(src.Fields.GetValueOrDefault(CustomField.TeamNumberKey));
            var rewritesShared = !currentDayOnly || isNewParticipant;
            if (srcSex is not null && (rewritesShared || participant.Sex is null))
                participant.Sex = srcSex;
            if (srcTeamNumber is not null && (rewritesShared || participant.ScoringTeamNumber is null))
                participant.ScoringTeamNumber = srcTeamNumber;
            var srcSociety = src.SportsSociety.Trim() is { Length: > 0 } fromFile
                ? fromFile
                : src.Fields.GetValueOrDefault(CustomField.SportsSocietyKey)?.Trim() ?? string.Empty;
            if (srcSociety.Length > 0 && (rewritesShared || participant.SportsSociety.Trim().Length == 0))
                participant.SportsSociety = srcSociety;

            // Additional-field values: a blank cell never clears a stored value (Р-19); an unknown field key is skipped.
            foreach (var (fieldKey, raw) in src.Fields)
            {
                if (!fieldDefs.TryGetValue(fieldKey, out var def))
                    continue;
                var value = def.Normalize(raw);
                if (value.Length == 0)
                    continue;
                if (fieldValues.TryGetValue((participant.Id, fieldKey), out var stored))
                {
                    // A day-scoped import fills a blank but does not rewrite an existing athlete's shared value
                    // (the same rule it applies to the built-in identity fields it was not told to update).
                    if (!currentDayOnly || isNewParticipant)
                        stored.Value = value;
                }
                else
                {
                    var row = new ParticipantFieldValue { ParticipantId = participant.Id, Key = fieldKey, Value = value };
                    db.ParticipantFieldValues.Add(row);
                    fieldValues[(participant.Id, fieldKey)] = row;
                }
            }

            var priorLinks = linksByParticipant.TryGetValue(participant.Id, out var l) ? l : [];

            // Current-day-only mode ignores the file's day info and enters the athlete on the target day.
            // Otherwise: a participant the file lists for no day (empty/blank ProgEvent) is entered on
            // every day, rather than being imported with no day membership at all.
            var dayNumbers = currentDayOnly
                ? [scope.TargetDayNumber]
                : src.DayNumbers.Count > 0 ? src.DayNumbers : days.Select(d => d.Number).ToList();

            // A source file may list the same day twice for one participant; entering it once is what the
            // import means, and a second link for the same (day, participant) is rejected by the unique index.
            foreach (var dayNumber in dayNumbers.Distinct())
            {
                if (!dayByNumber.TryGetValue(dayNumber, out var day))
                    continue; // a number with no matching day (shouldn't happen — caller created them)

                // The relay group on the row's relay days («3Е»), else its group — resolved per day entered, so a
                // relay-only runner leaves no empty individual group behind.
                var onRelayDay = src.RelayDayNumbers.Contains(dayNumber);
                var group = ResolveGroup(src.GroupOn(dayNumber));
                if (group is not null)
                    EnsureGroupOnDay(day.Id, group.Id);
                // A participant still without «Стать» gets the one the group gives (the same rule as any group change).
                if (participant.Sex is null && group is not null)
                    participant.Sex = SexRules.OfGroup(group.Name);

                // In per-day mode the file's payment goes onto every day this import enters the athlete on
                // (in current-day-only mode that is exactly the target day) — never onto their other days. A file that
                // pays per day (IOF: a fee per Start@raceNumber) gives each day its own; the late fee likewise.
                var importsDayPayment = paymentPerDay && ImportsPayment(scope, currentDayOnly, isNewParticipant);
                var dayPayment = importsDayPayment && src.PaymentOn(dayNumber).Trim() is { Length: > 0 } paid
                    ? paid
                    : null;
                var dayRaised = importsDayPayment && src.PaysRaisedFeeOn(dayNumber);
                var dayChip = ImportedChip(src.ChipOn(dayNumber));

                var link = priorLinks.FirstOrDefault(x => x.EventDayId == day.Id);
                if (link is null)
                {
                    var newLink = new ParticipantDay
                    {
                        EventDayId = day.Id,
                        ParticipantId = participant.Id,
                        Order = ++linkOrderByDay[day.Id],
                        GroupId = group?.Id,
                        Chip = dayChip ?? string.Empty,
                        Payment = dayPayment ?? string.Empty,
                        PaysRaisedFee = dayRaised,
                        StartTime = src.StartTimeOn(dayNumber)
                    };
                    db.ParticipantDays.Add(newLink);
                    // Track it so a later pass over the same participant updates this link instead of
                    // adding a second one for the day.
                    priorLinks.Add(newLink);
                }
                else
                {
                    // On a relay day a runner already on a team keeps the team's group (Р-22); the relay pass below
                    // moves them when the file names a team.
                    if (!(onRelayDay && link.TeamId is not null))
                        link.GroupId = group?.Id;
                    // A blank (or "0") chip in the file is "no information": the chip handed out at the desk
                    // must survive a re-import of the entries.
                    if (dayChip is { } chip)
                        link.Chip = chip;
                    if (dayPayment is not null)
                        link.Payment = dayPayment;
                    if (dayRaised)
                        link.PaysRaisedFee = true;
                    // A start time from the file (IOF StartList: the day's own Start, else the one for every day); a
                    // null never clears a drawn one, and a day-only import rewrites an existing link's start only when
                    // «Старт» is ticked.
                    if (src.StartTimeOn(dayNumber) is { } startTime
                        && (!currentDayOnly || scope.UpdateFields.HasFlag(ParticipantUpdateFields.StartTime)))
                        link.StartTime = startTime;
                }

                var dayLink = priorLinks.First(x => x.EventDayId == day.Id);
                if (onRelayDay)
                {
                    // The file's relay day: the team by its exact name in the relay group (no numbers in the file).
                    var teamName = src.RelayTeamName.Trim();
                    if (teamName.Length > 0 && group is not null)
                        relayRows.Add(new RelayImportRow(dayLink, day.Id, group.Id, src.RelayTeamNumber, teamName, src.RelayLeg));
                    else if (dayLink.TeamId is null)
                        relayWithoutTeam++;
                }
                else if (src.RelayTeamNumber is { } teamNumber && relayDays.Contains(dayNumber))
                {
                    relayRows.Add(new RelayImportRow(
                        dayLink, day.Id, group?.Id, teamNumber, src.RelayTeamName.Trim(), src.RelayLeg));
                }
                else if (group is not null && src.Team.Trim() is { Length: > 0 } rogaineTeam
                         && rogaineGroupDays.Contains((dayNumber, GroupNameMatch.Key(group.Name))))
                {
                    // A rogaine group of the day: the row's «Команда» is the runner's team there. A runner already on a
                    // team keeps it in a day-scoped import unless «Команда» is ticked (or they are new).
                    var rewrites = !currentDayOnly || isNewParticipant || scope.UpdateFields.HasFlag(ParticipantUpdateFields.Team);
                    rogaineRows.Add(new RogaineImportRow(dayLink, day.Id, group.Id, rogaineTeam, rewrites));
                }
            }

            processed++;
            // Tick the counter in place every so often (and on the last row) so the overlay updates
            // without one log line per participant.
            if (processed % 25 == 0 || processed == total)
                progress?.Report(ImportProgress.Counted(ImportStage.Participants, processed, total));
        }

        await db.SaveChangesAsync(cancellationToken);
        if (relayGroupsToMark is { Count: > 0 })
            await MarkRelayGroupsAsync(db, relayGroupsToMark, dayByNumber, groups, cancellationToken);
        var relay = relayRows.Count > 0
            ? await ImportRelayLegsAsync(db, relayRows, cancellationToken)
            : default;
        if (rogaineRows.Count > 0)
            await ImportRogaineTeamsAsync(db, rogaineRows, cancellationToken);
        var usedRegions = (await db.Participants.Where(p => p.RegionId != null).Select(p => p.RegionId!.Value)
            .Distinct().ToListAsync(cancellationToken)).ToHashSet();
        await tx.CommitAsync(cancellationToken);
        progress?.Report(ImportProgress.Of(ImportStage.Done));

        return new ParticipantImportResult(Added: added, Updated: updated, DaysCreated: daysCreated,
            RelayTeamsCreated: relay.TeamsCreated, RelayUnplaced: relay.Unplaced, RelayWithoutTeam: relayWithoutTeam,
            EmptyTeamRegions: EmptyTeamRegions(regions, usedRegions));
    }

    // A row's rogaine team on one day: the team named so in the group (TextKey), made without a number when missing.
    private sealed record RogaineImportRow(ParticipantDay Link, Guid DayId, Guid GroupId, string TeamName, bool Rewrites);

    private static async Task ImportRogaineTeamsAsync(
        EventDbContext db, IReadOnlyList<RogaineImportRow> rows, CancellationToken cancellationToken)
    {
        var dayIds = rows.Select(r => r.DayId).ToHashSet();
        var teams = await db.Teams.Where(t => dayIds.Contains(t.EventDayId)).ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            if (row.Link.TeamId is not null && !row.Rewrites)
                continue;
            var team = teams.FirstOrDefault(t => t.EventDayId == row.DayId && t.GroupId == row.GroupId
                && TextKey.Same(t.Name.Trim(), row.TeamName));
            if (team is null)
            {
                team = new Team { EventDayId = row.DayId, GroupId = row.GroupId, Name = row.TeamName };
                db.Teams.Add(team);
                teams.Add(team);
            }
            row.Link.TeamId = team.Id;
            row.Link.Leg = null;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    // Regions nobody is in whose name is another region's plus a number («м.Київ8» beside «м.Київ», «Чернівецька 2»
    // beside «Чернівецька»): left by an import from before the region's team number was read apart.
    private static IReadOnlyList<string> EmptyTeamRegions(IReadOnlyList<Region> regions, IReadOnlySet<Guid> used)
    {
        var names = regions.Select(r => r.Name).ToList();
        return regions
            .Where(r => !used.Contains(r.Id))
            .Where(r =>
            {
                var name = r.Name.Trim();
                var digits = 0;
                while (digits < name.Length && char.IsAsciiDigit(name[name.Length - 1 - digits]))
                    digits++;
                if (digits == 0 || digits == name.Length)
                    return false;
                var bare = name[..^digits].TrimEnd(' ', '-', '–', '_');
                return bare.Length > 0 && names.Any(n => TextKey.Same(n, bare));
            })
            .Select(r => r.Name)
            .OrderBy(n => n, StringComparer.CurrentCulture)
            .ToList();
    }

    // The group-days the file runs as a relay while neither the day nor the group does yet: their discipline becomes
    // the relay (the caller decided which — it knows the discipline strategies).
    private static async Task MarkRelayGroupsAsync(
        EventDbContext db, IReadOnlyCollection<RelayGroupDay> marks, IReadOnlyDictionary<int, EventDay> dayByNumber,
        IReadOnlyList<Group> groups, CancellationToken cancellationToken)
    {
        var settings = await db.GroupDaySettings.ToListAsync(cancellationToken);
        foreach (var mark in marks)
        {
            if (!dayByNumber.TryGetValue(mark.DayNumber, out var day)
                || GroupNameMatch.Find(groups, mark.GroupName, g => g.Name) is not { } group)
                continue;
            if (settings.FirstOrDefault(s => s.EventDayId == day.Id && s.GroupId == group.Id) is { } row)
                row.DisciplineOverride = DisciplineId.Relay;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    // The chip an import row carries, or null when it carries none ("" and "0" both mean "no chip").
    private static string? ImportedChip(string? raw) => ImportedNumber(ChipText.Clean(raw));

    // The bib number an import row carries, or null when it carries none — the same rule as the chip: a blank
    // or "0" cell is "no information", so the number given at the desk survives a re-import of the entries.
    private static string? ImportedNumber(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        return value.Length == 0 || value == "0" ? null : value;
    }

    // One imported runner's relay entry on a day: the team (by number, else by its exact name in the row's group — a
    // UOF file has no team numbers) and the leg (null ⇒ the next free one).
    private sealed record RelayImportRow(
        ParticipantDay Link, Guid DayId, Guid? GroupId, int? TeamNumber, string TeamName, int? Leg);

    // The relay part of an import (Р-20…Р-22): a numbered row's team is matched by number on the day, a row without a
    // number by its exact name in its group (the team the runner is already on first), else the team is created in
    // the row's group — without a number when the file gives none. A group-day with no leg count gets one from the
    // file (the highest leg, else the largest team). Each runner goes on their leg, taking it from whoever held it;
    // the rest (no leg in the file, or a leg taken / out of range) the team's next free leg; with no leg free the
    // runner stays on the team «без етапу», to be fixed on «Команди». The runner's group on the day becomes the
    // team's. Runs inside the import's transaction; returns the teams created and the runners left without a leg.
    private static async Task<(int TeamsCreated, int Unplaced)> ImportRelayLegsAsync(
        EventDbContext db, List<RelayImportRow> rows, CancellationToken cancellationToken)
    {
        var dayIds = rows.Select(r => r.DayId).ToHashSet();
        var teams = OrderTeams(await db.Teams.Where(t => dayIds.Contains(t.EventDayId)).ToListAsync(cancellationToken));
        var byNumber = teams.Where(t => t.Number is not null).ToDictionary(t => (t.EventDayId, t.Number!.Value));
        var byName = teams.GroupBy(t => (t.EventDayId, t.GroupId, Name: t.Name.Trim()))
            .ToDictionary(g => g.Key, g => g.ToList());
        var created = 0;

        // 1. Teams (a team needs a group — a row without one is skipped).
        var resolved = new List<(RelayImportRow Row, Team Team)>(rows.Count);
        foreach (var row in rows)
        {
            Team? team;
            if (row.TeamNumber is { } number)
            {
                if (number <= 0)
                    continue;
                if (!byNumber.TryGetValue((row.DayId, number), out team))
                {
                    if (row.GroupId is not { } gid)
                        continue;
                    team = new Team { EventDayId = row.DayId, GroupId = gid, Number = number, Name = row.TeamName };
                    db.Teams.Add(team);
                    byNumber[(row.DayId, number)] = team;
                    created++;
                }
                else if (team.Name.Length == 0 && row.TeamName.Length > 0)
                {
                    team.Name = row.TeamName;
                }
            }
            else
            {
                if (row.GroupId is not { } gid || row.TeamName.Length == 0)
                    continue;
                var key = (row.DayId, gid, row.TeamName);
                var named = byName.TryGetValue(key, out var list) ? list : null;
                team = named?.FirstOrDefault(t => t.Id == row.Link.TeamId) ?? named?.FirstOrDefault();
                if (team is null)
                {
                    team = new Team { EventDayId = row.DayId, GroupId = gid, Number = null, Name = row.TeamName };
                    db.Teams.Add(team);
                    byName[key] = [team];
                    created++;
                }
            }
            resolved.Add((row, team));
        }
        await db.SaveChangesAsync(cancellationToken);
        if (resolved.Count == 0)
            return (created, 0);

        // 2. Leg counts: the group-day's own, else the file's — the highest leg given, else the largest team.
        var groupDays = resolved.Select(r => (r.Team.EventDayId, r.Team.GroupId)).ToHashSet();
        var settings = (await db.GroupDaySettings.Where(s => dayIds.Contains(s.EventDayId)).ToListAsync(cancellationToken))
            .Where(s => groupDays.Contains((s.EventDayId, s.GroupId)))
            .ToDictionary(s => (s.EventDayId, s.GroupId));
        foreach (var (key, gs) in settings)
        {
            if (gs.LegCount is not null)
                continue;
            var mine = resolved.Where(r => (r.Team.EventDayId, r.Team.GroupId) == key).ToList();
            var highest = mine.Max(r => r.Row.Leg ?? 0);
            gs.LegCount = Math.Max(1, highest > 0 ? highest : mine.GroupBy(r => r.Team.Id).Max(g => g.Count()));
        }
        int LegCountOf(Team team) =>
            settings.TryGetValue((team.EventDayId, team.GroupId), out var gs) ? Math.Max(1, gs.LegCount ?? 1) : 1;

        // 3. Legs, in file order: an explicit leg in range wins (the first row naming it, over whoever held it); the
        //    rest take the team's next free leg; none free ⇒ on the team without a leg.
        var importedLinks = resolved.Select(r => r.Row.Link.Id).ToHashSet();
        var teamIds = resolved.Select(r => r.Team.Id).ToHashSet();
        var holders = await db.ParticipantDays
            .Where(l => l.TeamId != null && teamIds.Contains(l.TeamId!.Value))
            .ToListAsync(cancellationToken);
        var claimed = teamIds.ToDictionary(t => t, _ => new HashSet<int>());
        var target = new Dictionary<Guid, (Guid TeamId, int? Leg)>();
        foreach (var (row, team) in resolved)
        {
            if (target.ContainsKey(row.Link.Id))
                continue;   // the same runner twice on one day — the first row counts
            if (row.Leg is { } leg && leg <= LegCountOf(team) && claimed[team.Id].Add(leg))
                target[row.Link.Id] = (team.Id, leg);
        }
        var kept = teamIds.ToDictionary(t => t, t => holders
            .Where(h => h.TeamId == t && h.Leg is { } l && !importedLinks.Contains(h.Id) && !claimed[t].Contains(l))
            .Select(h => h.Leg!.Value)
            .ToHashSet());
        var placedRows = new HashSet<Guid>(target.Keys);
        foreach (var (row, team) in resolved)
        {
            if (!placedRows.Add(row.Link.Id))
                continue;
            var free = Enumerable.Range(1, LegCountOf(team))
                .Cast<int?>()
                .FirstOrDefault(l => !claimed[team.Id].Contains(l!.Value) && !kept[team.Id].Contains(l!.Value));
            if (free is { } leg)
                claimed[team.Id].Add(leg);
            target[row.Link.Id] = (team.Id, free);
        }

        // 4. Free every leg about to be (re)assigned and every imported runner's old place, then assign — two saves.
        var wanted = target.Values.Where(v => v.Leg is not null).Select(v => (v.TeamId, v.Leg!.Value)).ToHashSet();
        foreach (var holder in holders.Where(h => h.Leg is { } l && wanted.Contains((h.TeamId!.Value, l))))
        {
            holder.TeamId = null;
            holder.Leg = null;
        }
        var linkById = resolved.Select(r => r.Row.Link).DistinctBy(l => l.Id).ToDictionary(l => l.Id);
        foreach (var link in linkById.Values)
        {
            link.TeamId = null;
            link.Leg = null;
        }
        await db.SaveChangesAsync(cancellationToken);

        var groupByTeam = resolved.Select(r => r.Team).DistinctBy(t => t.Id).ToDictionary(t => t.Id, t => t.GroupId);
        foreach (var (linkId, (teamId, leg)) in target)
        {
            var link = linkById[linkId];
            link.TeamId = teamId;
            link.Leg = leg;
            link.GroupId = groupByTeam[teamId];   // Р-22
        }
        await db.SaveChangesAsync(cancellationToken);
        return (created, target.Values.Count(v => v.Leg is null));
    }

    // Whether this import is allowed to bring the «Оплата» column at all. All-days mode may for a new athlete
    // always and for an existing one unless the preview's «оновлювати оплату» was unticked
    // (scope.UpdatePayment); a day-scoped import only when the user ticked it in the options modal. Applies to a
    // brand-new athlete too, which the per-field Update() check does not.
    private static bool ImportsPayment(ParticipantImportScope scope, bool currentDayOnly, bool isNewParticipant) =>
        currentDayOnly
            ? scope.UpdateFields.HasFlag(ParticipantUpdateFields.Payment)
            : isNewParticipant || scope.UpdatePayment;

    // Get-or-create against an in-memory tracked list + the DbSet (added rows are saved with the batch).
    private static Guid? ResolveLookup<T>(string name, List<T> cache, Func<string, T> create, DbSet<T> set)
        where T : class
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return null;
        var existing = cache.FirstOrDefault(e => TextKey.Same(NameOf(e), trimmed));
        if (existing is null)
        {
            existing = create(trimmed);
            set.Add(existing);
            cache.Add(existing);
        }
        return IdOf(existing);
    }

    private static string NameOf(object e) => e switch
    {
        Region r => r.Name,
        Club c => c.Name,
        Dussh d => d.Name,
        _ => string.Empty
    };

    private static Guid IdOf(object e) => e switch
    {
        Region r => r.Id,
        Club c => c.Id,
        Dussh d => d.Id,
        _ => Guid.Empty
    };
}
