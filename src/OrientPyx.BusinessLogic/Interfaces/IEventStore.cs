using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// Abstraction over a single competition's database, addressed by its folder path.
/// Implemented in DataAccess; keeps EF Core out of BusinessLogic.
/// Every Update*/Delete* below is a no-op when the target row is missing.
/// </summary>
public interface IEventStore
{
    /// <summary>Creates the event database and schema for a folder if it does not exist.</summary>
    Task EnsureCreatedAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Merges the write-ahead log back into the main database file so the <c>event.db</c> on disk is
    /// self-contained (no pending data left only in the <c>-wal</c> sidecar). Used before exporting a
    /// competition so the archived database includes the latest committed changes even if the live
    /// connection is still open.
    /// </summary>
    Task CheckpointAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checkpoints the write-ahead log and releases every pooled connection to this competition's
    /// database, so its files are no longer held open by this process. Needed before the competition
    /// folder is moved or renamed — Windows refuses to rename a folder holding an open file.
    /// </summary>
    Task ReleaseAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task<CompetitionInfo?> GetCompetitionInfoAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task SaveCompetitionInfoAsync(string eventFolderPath, CompetitionInfo info, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets only the "hidden from the selection list" flag on the competition metadata row, without
    /// touching any other field (so it is safe to toggle from the picker without a full round-trip).
    /// </summary>
    Task SetHiddenAsync(string eventFolderPath, bool hidden, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets only the "participants page offers the roster view" flag on the competition metadata row,
    /// leaving every other field alone (same narrow-write reasoning as <see cref="SetHiddenAsync"/>).
    /// </summary>
    Task SetRosterEnabledAsync(string eventFolderPath, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets only the competition's copy of the points rules it references (<see cref="CompetitionInfo.PointsRulesJson"/>,
    /// null = none), leaving every other field alone.
    /// </summary>
    Task SetPointsRulesJsonAsync(string eventFolderPath, string? json, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets only the competition's copy of its plugins' names (<see cref="CompetitionInfo.PluginsJson"/>, null = none),
    /// leaving every other field alone.
    /// </summary>
    Task SetPluginsJsonAsync(string eventFolderPath, string? json, CancellationToken cancellationToken = default);

    /// <summary>Ordered by number.</summary>
    Task<IReadOnlyList<EventDay>> GetDaysAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task AddDayAsync(string eventFolderPath, EventDay day, CancellationToken cancellationToken = default);

    Task UpdateDayAsync(string eventFolderPath, EventDay day, CancellationToken cancellationToken = default);

    /// <summary>Sets a day's 1-based number.</summary>
    Task UpdateDayNumberAsync(string eventFolderPath, Guid dayId, int newNumber, CancellationToken cancellationToken = default);

    Task DeleteDayAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>Ordered by sort order.</summary>
    Task<IReadOnlyList<ControlPoint>> GetControlPointsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    Task AddControlPointAsync(string eventFolderPath, ControlPoint point, CancellationToken cancellationToken = default);

    /// <summary>Adds several control points to a day in one transaction (e.g. an XML import).</summary>
    Task AddControlPointsAsync(string eventFolderPath, IReadOnlyList<ControlPoint> points, CancellationToken cancellationToken = default);

    /// <summary>Deletes a day's existing control points and inserts the supplied set in one transaction.</summary>
    Task ReplaceControlPointsAsync(string eventFolderPath, Guid dayId, IReadOnlyList<ControlPoint> points, CancellationToken cancellationToken = default);

    Task UpdateControlPointAsync(string eventFolderPath, ControlPoint point, CancellationToken cancellationToken = default);

    Task DeleteControlPointAsync(string eventFolderPath, Guid pointId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the disabled («проблемний КП») flag across a day's control points: every point whose id is in
    /// <paramref name="disabledPointIds"/> is flagged disabled, the rest cleared, in one transaction.
    /// Returns the number of points whose flag actually changed.
    /// </summary>
    Task<int> SetControlPointsDisabledAsync(
        string eventFolderPath, Guid dayId, IReadOnlyCollection<Guid> disabledPointIds,
        CancellationToken cancellationToken = default);

    /// <summary>Ordered by name.</summary>
    Task<IReadOnlyList<Group>> GetGroupsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task AddGroupAsync(string eventFolderPath, Group group, CancellationToken cancellationToken = default);

    Task UpdateGroupAsync(string eventFolderPath, Group group, CancellationToken cancellationToken = default);

    Task DeleteGroupAsync(string eventFolderPath, Guid groupId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Folds the source group into the target in one transaction: participants and day settings move over
    /// (on a day both groups run, the target's settings win), then the source group is deleted.
    /// </summary>
    Task MergeGroupAsync(string eventFolderPath, Guid sourceGroupId, Guid targetGroupId, CancellationToken cancellationToken = default);

    /// <summary>Entry fee is shared across all days.</summary>
    Task UpdateGroupEntryFeeAsync(string eventFolderPath, Guid groupId, decimal? entryFee, CancellationToken cancellationToken = default);

    /// <summary>Both bounds inclusive, either optional; shared across days.</summary>
    Task UpdateGroupAgeWindowAsync(string eventFolderPath, Guid groupId, int? minBirthYear, int? maxBirthYear, CancellationToken cancellationToken = default);

    /// <summary>Sets a group's «Мін. сума віку» (<see cref="Entities.Group.MinAgeSum"/>); null clears it.</summary>
    Task UpdateGroupMinAgeSumAsync(string eventFolderPath, Guid groupId, int? minAgeSum, CancellationToken cancellationToken = default);

    /// <summary>Ordered by sort order.</summary>
    Task<IReadOnlyList<GroupDaySettings>> GetGroupDaySettingsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>Across all days — callers use this to decide cascade deletion.</summary>
    Task<int> CountGroupDaySettingsForGroupAsync(string eventFolderPath, Guid groupId, CancellationToken cancellationToken = default);

    Task AddGroupDaySettingsAsync(string eventFolderPath, GroupDaySettings settings, CancellationToken cancellationToken = default);

    /// <summary>Adds several group-day settings rows in one transaction (e.g. "pull all groups").</summary>
    Task AddGroupDaySettingsRangeAsync(string eventFolderPath, IReadOnlyList<GroupDaySettings> settings, CancellationToken cancellationToken = default);

    Task UpdateGroupDaySettingsAsync(string eventFolderPath, GroupDaySettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// «Віднятий час на перегонах»: sets <c>GroupDaySettings.NeutralLegs</c> (the stored text of <c>NeutralLegList</c>) of the day's
    /// groups named in <paramref name="legsByGroup"/> (group id → text); the other groups keep theirs. Returns how many
    /// rows changed. The only writer of the field — <see cref="UpdateGroupDaySettingsAsync"/> leaves it alone.
    /// </summary>
    Task<int> SetNeutralLegsAsync(string eventFolderPath, Guid dayId, IReadOnlyDictionary<Guid, string> legsByGroup, CancellationToken cancellationToken = default);

    /// <summary>
    /// «Поправка часу станцій»: sets <c>EventDay.ClockOffsetsJson</c> (the stored text of <c>ClockOffsets</c>; blank = none) of
    /// the day. The only writer of the field — <see cref="UpdateDayAsync"/> leaves it alone. Raw read-outs are not touched.
    /// </summary>
    Task SetClockOffsetsAsync(string eventFolderPath, Guid dayId, string json, CancellationToken cancellationToken = default);

    Task DeleteGroupDaySettingsAsync(string eventFolderPath, Guid settingsId, CancellationToken cancellationToken = default);

    /// <summary>Re-numbers the day's group order («Порядок груп»): the groups in <paramref name="groupIdsInOrder"/> get
    /// <c>Order</c> 1, 2, … in list order; a day group not listed keeps its relative place after them. Tracked rows only
    /// (undoable).</summary>
    Task ReorderGroupDaySettingsAsync(string eventFolderPath, Guid dayId, IReadOnlyList<Guid> groupIdsInOrder, CancellationToken cancellationToken = default);

    /// <summary>Returns all scatter («розсіювання») variant rows for a day (across every group), ordered by
    /// their sort order. Empty when the day has no scatter groups.</summary>
    Task<IReadOnlyList<GroupCourseVariant>> GetCourseVariantsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>Replaces a group's scatter variants for a day: deletes the existing (day, group) rows and
    /// inserts <paramref name="variants"/> in one transaction. An empty list just clears them (e.g. when the
    /// group stops being a scatter course).</summary>
    Task ReplaceCourseVariantsForGroupAsync(string eventFolderPath, Guid dayId, Guid groupId, IReadOnlyList<GroupCourseVariant> variants, CancellationToken cancellationToken = default);

    /// <summary>Ordered by number.</summary>
    Task<IReadOnlyList<RentalChip>> GetRentalChipsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task AddRentalChipAsync(string eventFolderPath, RentalChip chip, CancellationToken cancellationToken = default);

    /// <summary>Adds several rental chips in one transaction (e.g. a bulk range or a file import).</summary>
    Task AddRentalChipsAsync(string eventFolderPath, IReadOnlyList<RentalChip> chips, CancellationToken cancellationToken = default);

    Task UpdateRentalChipAsync(string eventFolderPath, RentalChip chip, CancellationToken cancellationToken = default);

    /// <summary>Marks the chips as handed back at <paramref name="returnedAt"/> — one already handed back keeps its first
    /// time — or, with null, as not handed back. Returns how many rows changed.</summary>
    Task<int> SetRentalChipsReturnedAsync(string eventFolderPath, IReadOnlyList<Guid> chipIds, DateTimeOffset? returnedAt, CancellationToken cancellationToken = default);

    /// <summary>Removes a rental chip by id. Does nothing if it is missing.</summary>
    Task DeleteRentalChipAsync(string eventFolderPath, Guid chipId, CancellationToken cancellationToken = default);

    /// <summary>Removes every rental chip from the competition. Returns how many were deleted.</summary>
    Task<int> DeleteAllRentalChipsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    /// <summary>Returns the competition's regions, ordered by name.</summary>
    Task<IReadOnlyList<Region>> GetRegionsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task AddRegionAsync(string eventFolderPath, Region region, CancellationToken cancellationToken = default);

    Task UpdateRegionAsync(string eventFolderPath, Region region, CancellationToken cancellationToken = default);

    Task DeleteRegionAsync(string eventFolderPath, Guid regionId, CancellationToken cancellationToken = default);

    /// <summary>Sets RegionId to null on every participant referencing it.</summary>
    Task ClearParticipantsRegionAsync(string eventFolderPath, Guid regionId, CancellationToken cancellationToken = default);

    /// <summary>Ordered by name.</summary>
    Task<IReadOnlyList<Club>> GetClubsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task AddClubAsync(string eventFolderPath, Club club, CancellationToken cancellationToken = default);

    Task UpdateClubAsync(string eventFolderPath, Club club, CancellationToken cancellationToken = default);

    Task DeleteClubAsync(string eventFolderPath, Guid clubId, CancellationToken cancellationToken = default);

    /// <summary>Sets ClubId to null on every participant referencing it.</summary>
    Task ClearParticipantsClubAsync(string eventFolderPath, Guid clubId, CancellationToken cancellationToken = default);

    /// <summary>Sports schools (ДЮСШ), ordered by name.</summary>
    Task<IReadOnlyList<Dussh>> GetDusshesAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task AddDusshAsync(string eventFolderPath, Dussh dussh, CancellationToken cancellationToken = default);

    Task UpdateDusshAsync(string eventFolderPath, Dussh dussh, CancellationToken cancellationToken = default);

    Task DeleteDusshAsync(string eventFolderPath, Guid dusshId, CancellationToken cancellationToken = default);

    /// <summary>Sets DusshId to null on every participant referencing it.</summary>
    Task ClearParticipantsDusshAsync(string eventFolderPath, Guid dusshId, CancellationToken cancellationToken = default);

    /// <summary>Ordered by surname then name.</summary>
    Task<IReadOnlyList<Participant>> GetParticipantsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task AddParticipantAsync(string eventFolderPath, Participant participant, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes every participant, every participant-day link and every relay team from the
    /// competition. Returns how many participants were deleted.
    /// </summary>
    Task<int> DeleteAllParticipantsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task UpdateParticipantAsync(string eventFolderPath, Participant participant, CancellationToken cancellationToken = default);

    /// <summary>Writes only the participant's region (null clears it), so the person's other fields saved at the same
    /// moment are never put back. No-op if the participant is missing.</summary>
    Task SetParticipantRegionAsync(string eventFolderPath, Guid participantId, Guid? regionId, CancellationToken cancellationToken = default);

    /// <summary>Writes only the participant's club (null clears it), so the person's other fields saved at the same
    /// moment are never put back. No-op if the participant is missing.</summary>
    Task SetParticipantClubAsync(string eventFolderPath, Guid participantId, Guid? clubId, CancellationToken cancellationToken = default);

    /// <summary>Writes only the participant's ДЮСШ (null clears it), so the person's other fields saved at the same
    /// moment are never put back. No-op if the participant is missing.</summary>
    Task SetParticipantDusshAsync(string eventFolderPath, Guid participantId, Guid? dusshId, CancellationToken cancellationToken = default);

    Task DeleteParticipantAsync(string eventFolderPath, Guid participantId, CancellationToken cancellationToken = default);

    Task SetParticipantPaysRaisedFeeAsync(string eventFolderPath, Guid participantId, bool paysRaisedFee, CancellationToken cancellationToken = default);

    /// <summary>Sets <see cref="Entities.Participant.CheckedIn"/> («Мандатку пройдено») on every listed participant in
    /// one transaction; unknown ids are skipped. Returns the number of rows whose value actually changed.</summary>
    Task<int> SetParticipantsCheckedInAsync(string eventFolderPath, IReadOnlyList<Guid> participantIds, bool checkedIn, CancellationToken cancellationToken = default);

    /// <summary>Every participant↔discount link in the competition.</summary>
    Task<IReadOnlyList<ParticipantDiscount>> GetParticipantDiscountsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds or removes the link marking that a participant gets a discount. Idempotent: turning a link
    /// on when it already exists (or off when it doesn't) is a no-op.
    /// </summary>
    Task SetParticipantDiscountAsync(string eventFolderPath, Guid participantId, Guid discountId, bool on, CancellationToken cancellationToken = default);

    /// <summary>Ordered by sort order.</summary>
    Task<IReadOnlyList<ParticipantDay>> GetParticipantDaysAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads every table a per-day view needs (links, participants, groups, day settings, control points,
    /// regions/clubs/ДЮСШ, days, competition info) inside ONE transaction, so the returned lists are all
    /// from the same consistent snapshot. Use this instead of issuing the reads one by one: separate reads
    /// each open their own connection and, under WAL, may land on different snapshots when a write happens
    /// in between — which mixes stale and fresh rows into one result.
    /// </summary>
    Task<EventDaySnapshot> GetDaySnapshotAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>Across all days — the roster («Мандатка») source.</summary>
    Task<IReadOnlyList<ParticipantDay>> GetAllParticipantDaysAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a participant's group on a day, creating the link when the participant does not run that day
    /// yet, and returns the link's id. Look-up and insert happen in ONE transaction, so two concurrent
    /// callers cannot both decide the link is missing and each add one (which used to leave a duplicate
    /// that printed the runner twice on every protocol). An existing link keeps its chip/order/start time.
    /// </summary>
    Task<Guid> SetParticipantDayGroupAsync(string eventFolderPath, Guid participantId, Guid dayId, Guid? groupId, CancellationToken cancellationToken = default);

    /// <summary>Across all days — callers use this to decide cascade deletion.</summary>
    Task<int> CountParticipantDaysForParticipantAsync(string eventFolderPath, Guid participantId, CancellationToken cancellationToken = default);

    Task AddParticipantDayAsync(string eventFolderPath, ParticipantDay link, CancellationToken cancellationToken = default);

    /// <summary>Updates a participant-day link (group, chip, start, order, out-of-competition). Deliberately
    /// does NOT touch <see cref="ParticipantDay.ResultStatusOverride"/> — that judge override has its own
    /// writer (<see cref="SetParticipantDayResultStatusAsync"/>) so the debounced row save can't wipe it.
    /// Does nothing if the link is missing.</summary>
    Task UpdateParticipantDayAsync(string eventFolderPath, ParticipantDay link, CancellationToken cancellationToken = default);

    /// <summary>Writes only the assigned start time on one participant-day link (null clears it). The cells of a row are
    /// saved at once, so a write of one field must not carry the others. No-op if the link is missing.</summary>
    Task SetParticipantDayStartTimeAsync(string eventFolderPath, Guid linkId, TimeSpan? startTime, CancellationToken cancellationToken = default);

    /// <summary>Writes only «П/К» on one participant-day link (as <see cref="SetParticipantDayStartTimeAsync"/>).
    /// No-op if the link is missing.</summary>
    Task SetParticipantDayOutOfCompetitionAsync(string eventFolderPath, Guid linkId, bool outOfCompetition, CancellationToken cancellationToken = default);

    /// <summary>Writes only the result-status override on one participant-day link (the judge's manual
    /// status; null clears it back to the computed status). The sole writer of that column — kept separate
    /// from <see cref="UpdateParticipantDayAsync"/> so the row save never clobbers it. No-op if missing.</summary>
    Task SetParticipantDayResultStatusAsync(string eventFolderPath, Guid linkId, FinishStatus? status, CancellationToken cancellationToken = default);

    /// <summary>Writes only the points-correction «бонус» on one participant-day link (added to the computed
    /// «Бали»; may be positive or negative, null clears it). The sole writer of that column — kept separate
    /// from <see cref="UpdateParticipantDayAsync"/> so the debounced row save never clobbers it. No-op if
    /// the link is missing.</summary>
    Task SetParticipantDayBonusAsync(string eventFolderPath, Guid linkId, int? bonus, CancellationToken cancellationToken = default);

    /// <summary>Writes only the per-day payment («Оплата») on one participant-day link. The sole writer of
    /// that column — kept separate from <see cref="UpdateParticipantDayAsync"/> so the debounced row save
    /// never clobbers it. No-op if the link is missing.</summary>
    Task SetParticipantDayPaymentAsync(string eventFolderPath, Guid linkId, string payment, CancellationToken cancellationToken = default);

    /// <summary>Writes only the per-day raised-fee flag on one participant-day link. The sole writer of
    /// that column — kept separate from <see cref="UpdateParticipantDayAsync"/> so the debounced row save
    /// never clobbers it. No-op if the link is missing.</summary>
    Task SetParticipantDayRaisedFeeAsync(string eventFolderPath, Guid linkId, bool paysRaisedFee, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes only <see cref="CompetitionInfo.PaymentPerDay"/> plus the migrated payment and raised-fee
    /// values, in a single transaction: the participant-level payments in <paramref name="participantPayments"/>
    /// and the per-day ones in <paramref name="dayPayments"/> (keyed by participant-day link id). The
    /// raised-fee flag moves the same way (<paramref name="participantRaisedFees"/> /
    /// <paramref name="dayRaisedFees"/>), and the side the mode moves away from is cleared so the two can
    /// never disagree. Any map may be empty; missing rows are skipped. Kept as one store call so a
    /// half-migrated competition can't happen.
    /// </summary>
    Task SetPaymentPerDayAsync(
        string eventFolderPath,
        bool paymentPerDay,
        IReadOnlyDictionary<Guid, string> participantPayments,
        IReadOnlyDictionary<Guid, string> dayPayments,
        IReadOnlyDictionary<Guid, bool> participantRaisedFees,
        IReadOnlyDictionary<Guid, bool> dayRaisedFees,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the chip on many participant-day links at once, in a single transaction (used by bulk chip
    /// assignment). Each tuple is (participantId, dayId, chip); a missing link is skipped. One
    /// <see cref="DbContext.SaveChangesAsync"/> keeps it fast for a whole roster instead of one write
    /// per cell. Returns how many links were updated.
    /// </summary>
    Task<int> SetParticipantDayChipsBatchAsync(
        string eventFolderPath,
        IReadOnlyList<(Guid ParticipantId, Guid DayId, string Chip)> assignments,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies the participants of one day onto another, in a single transaction: for every source link
    /// whose participant is not yet on the target day, a new link is created carrying the fields the
    /// <paramref name="request"/> opts into. The group always comes across — a group absent from the
    /// target day is added to it (a <c>GroupDaySettings</c> row, course fields left blank), so the copied
    /// members land in a real group there. Participants already on the target day are left completely
    /// untouched (this never overwrites existing data), and a chip already held by someone else on the
    /// target day is dropped rather than duplicated, keeping chips unique per day. Returns the counts.
    /// </summary>
    Task<CopyParticipantsResult> CopyParticipantsBetweenDaysAsync(
        string eventFolderPath,
        CopyParticipantsRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the start time on many participant-day links at once, in a single transaction (used by the
    /// start draw). Each item is (link id, start time, handicap gap); the gap is written with the start (null clears
    /// it) unless the item keeps it; a missing link is skipped. One
    /// <see cref="DbContext.SaveChangesAsync"/> keeps a whole day's draw fast. Returns how many links were
    /// updated.
    /// </summary>
    Task<int> SetParticipantDayStartTimesBatchAsync(
        string eventFolderPath,
        IReadOnlyList<DrawStartAssignment> assignments,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the start number (<see cref="Entities.Participant.Number"/>, competition-level) on many
    /// participants at once, in a single transaction (used by bulk number assignment). Each tuple is
    /// (participantId, number text); a missing participant is skipped. One
    /// <see cref="DbContext.SaveChangesAsync"/> commits the whole assignment so nothing is lost to
    /// overlapping per-row autosaves. Returns how many participants were updated.
    /// </summary>
    Task<int> SetParticipantNumbersBatchAsync(
        string eventFolderPath,
        IReadOnlyList<(Guid ParticipantId, string Number)> assignments,
        CancellationToken cancellationToken = default);

    Task DeleteParticipantDayAsync(string eventFolderPath, Guid linkId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Imports a whole parsed UOF roster in a single database transaction. Resolves/creates the
    /// referenced regions, clubs, sports schools and groups, matches existing participants by FOU
    /// code (unless <paramref name="clearFirst"/> wipes the roster and its relay teams first — in
    /// current-day-only mode the target day's links and teams), attaches groups to the
    /// days their members run, and writes one participant-day link per referenced day. The days must
    /// already exist — the caller creates any missing ones (with their folders) beforehand. Reports
    /// coarse progress through <paramref name="progress"/> as it works. One <see cref="SaveChangesAsync"/>
    /// at the end keeps it fast for large files (instead of a transaction per row).
    /// </summary>
    /// <remarks><paramref name="relayDayNumbers"/>: the days on which a row's numbered relay team/leg is applied (the days
    /// running a relay group). A row's own relay days (<see cref="UofParticipant.RelayDayNumbers"/>, UOF «3Е») put the
    /// runner in its relay group there and on the team of that exact name in the group (created without a number when
    /// missing). <paramref name="relayGroupsToMark"/>: the group-days whose discipline becomes the relay. A group-day
    /// with no leg count gets one from the file (the highest leg, else the largest team); each runner goes on their leg
    /// (the team's next free leg when the file names none or it is taken) and, with no leg free, onto the team
    /// «без етапу». <paramref name="teamGroupDays"/>: the group-days running a team format without legs (rogaine) — a
    /// row's «Команда» (<see cref="UofParticipant.Team"/>) entered there puts the runner on the team of that name in the
    /// group (made without a number when missing). All in the same transaction.</remarks>
    Task<ParticipantImportResult> ImportParticipantsBatchAsync(
        string eventFolderPath,
        UofParticipantData data,
        bool clearFirst,
        int daysCreated,
        ParticipantImportScope scope,
        IProgress<ImportProgress>? progress,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<int>? relayDayNumbers = null,
        IReadOnlyCollection<RelayGroupDay>? relayGroupsToMark = null,
        IReadOnlyCollection<RelayGroupDay>? teamGroupDays = null);

    /// <summary>Ordered by Order (read sequence).</summary>
    Task<IReadOnlyList<FinishReadout>> GetFinishReadoutsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>One transaction per auto-read tick.</summary>
    Task AddFinishReadoutsAsync(string eventFolderPath, IReadOnlyList<FinishReadout> readouts, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates one finish read-out's editable fields (chip, start/finish times, punches + punch times, and
    /// the manual status override). Used by the finish-read edit modal. Does nothing if the read-out is
    /// missing. The <see cref="FinishReadout.Order"/>, day and content key are left untouched.
    /// </summary>
    Task UpdateFinishReadoutAsync(string eventFolderPath, FinishReadout readout, CancellationToken cancellationToken = default);

    /// <summary>Returns how many were deleted.</summary>
    Task<int> DeleteFinishReadoutsForDayAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>note → price/day, ordered by note.</summary>
    Task<IReadOnlyList<ChipPriceOverride>> GetChipPriceOverridesAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task AddChipPriceOverrideAsync(string eventFolderPath, ChipPriceOverride priceOverride, CancellationToken cancellationToken = default);

    Task UpdateChipPriceOverrideAsync(string eventFolderPath, ChipPriceOverride priceOverride, CancellationToken cancellationToken = default);

    Task DeleteChipPriceOverrideAsync(string eventFolderPath, Guid overrideId, CancellationToken cancellationToken = default);

    /// <summary>Ordered by name.</summary>
    Task<IReadOnlyList<EntryFeeDiscount>> GetEntryFeeDiscountsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task AddEntryFeeDiscountAsync(string eventFolderPath, EntryFeeDiscount discount, CancellationToken cancellationToken = default);

    Task UpdateEntryFeeDiscountAsync(string eventFolderPath, EntryFeeDiscount discount, CancellationToken cancellationToken = default);

    Task DeleteEntryFeeDiscountAsync(string eventFolderPath, Guid discountId, CancellationToken cancellationToken = default);

    /// <summary>Null when the day has no row yet — caller seeds from the app-level default.</summary>
    Task<string?> GetResultProtocolJsonAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    Task SaveResultProtocolJsonAsync(string eventFolderPath, Guid dayId, string json, CancellationToken cancellationToken = default);

    /// <summary>Null when the (day, kind) has no row yet — caller seeds from the kind's default.</summary>
    Task<string?> GetStartProtocolJsonAsync(string eventFolderPath, Guid dayId, StartProtocolKind kind, CancellationToken cancellationToken = default);

    Task SaveStartProtocolJsonAsync(string eventFolderPath, Guid dayId, StartProtocolKind kind, string json, CancellationToken cancellationToken = default);

    /// <summary>Null when the (day, kind) has no row yet — caller falls back to page defaults.</summary>
    Task<string?> GetDrawSettingsJsonAsync(string eventFolderPath, Guid dayId, DrawSettingsKind kind, CancellationToken cancellationToken = default);

    Task SaveDrawSettingsJsonAsync(string eventFolderPath, Guid dayId, DrawSettingsKind kind, string json, CancellationToken cancellationToken = default);

    /// <summary>Competition-level; null when none is stored.</summary>
    Task<string?> GetSummaryProtocolJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task SaveSummaryProtocolJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default);

    /// <summary>The overall team standings (<c>TeamStandingsSettings</c> as JSON), competition-level; null when none is stored.</summary>
    Task<string?> GetTeamStandingsJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task SaveTeamStandingsJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default);

    /// <summary>Participant statement («відомість»); null ⇒ caller seeds from the app-level default.</summary>
    Task<string?> GetStatementJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task SaveStatementJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default);

    /// <summary>The chip-scanning dialog's saved set-up (<see cref="Models.ChipScanSettings"/> JSON); null when none yet.</summary>
    Task<string?> GetChipScanJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task SaveChipScanJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default);

    /// <summary>The «Експорт IOF XML» page's saved options (<see cref="Models.IofExportSettings"/> JSON); null when none yet.</summary>
    Task<string?> GetIofExportJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task SaveIofExportJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default);

    /// <summary>Null when none is stored — caller seeds from the competition metadata.</summary>
    Task<string?> GetOnlinePublishJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task SaveOnlinePublishJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default);

    /// <summary>The competition on a MOP server (<see cref="Models.Mop.MopCompetitionSettings"/> JSON); null when none yet.</summary>
    Task<string?> GetMopJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task SaveMopJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default);

    /// <summary>Every saved discipline-settings row of the competition (day rows and competition rows, Р-11).</summary>
    Task<IReadOnlyList<PluginSettingsRow>> GetDisciplineSettingsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    /// <summary>Upserts the settings JSON of <paramref name="disciplineId"/> for <paramref name="dayId"/> (null = the
    /// competition-scoped row).</summary>
    Task SaveDisciplineSettingsAsync(
        string eventFolderPath, Guid? dayId, DisciplineId disciplineId, string json, CancellationToken cancellationToken = default);

    /// <summary>The competition's additional participant fields, in display order.</summary>
    Task<IReadOnlyList<CustomFieldDef>> GetCustomFieldDefsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    /// <summary>Adds a field; false (nothing written) when a field with the same key already exists.</summary>
    Task<bool> AddCustomFieldDefAsync(string eventFolderPath, CustomFieldDef field, CancellationToken cancellationToken = default);

    /// <summary>Updates a field's label, kind, options and order (the key never changes, Р-14).</summary>
    Task UpdateCustomFieldDefAsync(string eventFolderPath, CustomFieldDef field, CancellationToken cancellationToken = default);

    /// <summary>Deletes a field together with every participant's value of it (Р-15), in one transaction.</summary>
    Task DeleteCustomFieldDefAsync(string eventFolderPath, string key, CancellationToken cancellationToken = default);

    /// <summary>Every additional-field value of the competition — the stored ones plus the system fields' values read
    /// from the participants' columns («Стать» = «Ч» / «Ж», «№ команди»; <see cref="Models.SystemFieldValues"/>).</summary>
    Task<IReadOnlyList<ParticipantFieldValue>> GetParticipantFieldValuesAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    /// <summary>Sets one participant's value of a field; a blank value deletes the stored one. A system field
    /// (<see cref="Models.CustomField.IsSystemKey"/>) writes its participant column instead (a value the column cannot hold
    /// is ignored).</summary>
    Task SetParticipantFieldValueAsync(
        string eventFolderPath, Guid participantId, string key, string value, CancellationToken cancellationToken = default);

    /// <summary>«Заповнити стать за групою»: every participant without «Стать» gets the one the group of their first
    /// day (with a group) gives — a men's / women's group, never a mixed or unnamed one. Tracked updates in one
    /// SaveChanges (one undo step). Returns how many were filled.</summary>
    Task<int> FillParticipantSexFromGroupsAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    /// <summary>The saved CSV/Excel column mapping for a header set; null when none.</summary>
    Task<string?> GetImportMappingJsonAsync(string eventFolderPath, string headerSetHash, CancellationToken cancellationToken = default);

    Task SaveImportMappingJsonAsync(
        string eventFolderPath, string headerSetHash, string json, CancellationToken cancellationToken = default);

    /// <summary>Competition-level; null when none is stored.</summary>
    Task<string?> GetMonitorJsonAsync(string eventFolderPath, CancellationToken cancellationToken = default);

    Task SaveMonitorJsonAsync(string eventFolderPath, string json, CancellationToken cancellationToken = default);

    // --- Relay teams (Р-20…Р-22)

    /// <summary>The day's relay teams, by number.</summary>
    Task<IReadOnlyList<Team>> GetTeamsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    Task AddTeamsAsync(string eventFolderPath, IReadOnlyList<Team> teams, CancellationToken cancellationToken = default);

    /// <summary>Updates number/name/club/region/«П/К»/status override and the group (the runners follow, Р-22).</summary>
    Task UpdateTeamAsync(string eventFolderPath, Team team, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives teams of the day new numbers (null = no number) in one transaction; a number may move from one team to
    /// another. False — and nothing written — when two teams of the day would end up with one number (Р-20).
    /// </summary>
    Task<bool> SetTeamNumbersAsync(
        string eventFolderPath, Guid dayId, IReadOnlyList<TeamNumberChange> numbers, CancellationToken cancellationToken = default);

    /// <summary>Deletes a team and frees its legs (the runners stay on the day).</summary>
    Task DeleteTeamAsync(string eventFolderPath, Guid teamId, CancellationToken cancellationToken = default);

    /// <summary>Deletes every team of a group on a day (the group left the day), freeing their legs.</summary>
    Task DeleteTeamsForGroupDayAsync(string eventFolderPath, Guid dayId, Guid groupId, CancellationToken cancellationToken = default);

    /// <summary>The day's number courses (relay leg numbers, <see cref="Enums.RelayCourseMode.ByBib"/>, Р-41; scatter map
    /// variants).</summary>
    Task<IReadOnlyList<LegCourseAssignment>> GetLegCourseAssignmentsAsync(string eventFolderPath, Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the course of each given leg number on the day (an existing row for the same team number and leg is
    /// replaced; a blank course key removes it). Other leg numbers are left as they are. One transaction.
    /// </summary>
    Task UpsertLegCourseAssignmentsAsync(string eventFolderPath, Guid dayId, IReadOnlyList<LegCourseAssignment> assignments, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a group's number courses on the day (a course import): the rows naming the group are deleted, then the
    /// given ones written — a row for a number and leg another row already holds takes it over. One transaction.
    /// </summary>
    Task ReplaceGroupLegCourseAssignmentsAsync(
        string eventFolderPath, Guid dayId, Guid groupId, IReadOnlyList<LegCourseAssignment> assignments,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes the day's team rankings («Заліки») in one transaction — only what the change lists. A link that is
    /// already there (or already gone), a group added to its own ranking and a points choice the group does not count
    /// in are skipped.
    /// </summary>
    Task ChangeTeamRankingsAsync(string eventFolderPath, Guid dayId, TeamRankingChanges changes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a runner (participant-day link of the team's day) on a leg — or, with a null link, clears the leg. The
    /// leg's previous runner and the runner's previous leg are freed; the runner takes the team's group (Р-22).
    /// </summary>
    Task<bool> AssignRelayLegAsync(string eventFolderPath, Guid teamId, int leg, Guid? linkId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a runner (participant-day link of the team's day) on a team without a leg — a rogaine team's member. The
    /// runner leaves their previous team (and leg) and takes the team's group. False when the team or the link is
    /// missing, or the link is of another day.
    /// </summary>
    Task<bool> AssignTeamMemberAsync(string eventFolderPath, Guid teamId, Guid linkId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes a runner (participant-day link) off their relay team — with or without a leg; they stay on the day in
    /// their group. False when there is no such link; true otherwise (also when the runner was on no team).
    /// </summary>
    Task<bool> ReleaseTeamRunnerAsync(string eventFolderPath, Guid linkId, CancellationToken cancellationToken = default);

    /// <summary>Saves a relay group's settings (legs, mass start, restarts, restart ranking).</summary>
    Task UpdateRelaySettingsAsync(
        string eventFolderPath, Guid settingsId, int? legCount, TimeSpan? massStartTime, string restartTimesJson,
        RelayRestartRanking restartRanking, CancellationToken cancellationToken = default);

    /// <summary>Saves how a relay group gives its legs their courses (Р-41).</summary>
    Task UpdateRelayCourseSettingsAsync(
        string eventFolderPath, Guid settingsId, RelayCourseMode mode, string teamCourseSet,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Undo (Ctrl+Z): puts back what the journalled step <paramref name="stepId"/> changed — all of it or nothing, in
    /// one transaction, only when every row it changed is still as the step left it and the state after the revert
    /// breaks no uniqueness, reference or closed-day rule. Called under the undo scope of a new step, so the revert is
    /// journalled too (redo = revert of the revert). The journal lives in the process that owns <c>event.db</c>; a
    /// step of another owner (<c>UndoScope.Owner</c>) is <see cref="UndoRevertStatus.NotFound"/>.
    /// </summary>
    Task<UndoRevertResult> RevertUndoStepAsync(string eventFolderPath, Guid stepId, CancellationToken cancellationToken = default);
}
