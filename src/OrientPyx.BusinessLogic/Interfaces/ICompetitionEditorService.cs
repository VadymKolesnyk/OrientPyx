using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// Reads and edits the current competition's metadata and days, operating on the event
/// selected in <see cref="ISessionService"/>. Keeps event-folder paths and EF Core out of
/// the presentation layer.
/// With no competition (or day) selected every member below is inert: reads return an empty
/// result or null, writes are a no-op — as is a per-day write for a participant who does not run
/// that day. Only deviations from that are documented.
/// </summary>
public interface ICompetitionEditorService
{
    Task<CompetitionInfo?> GetInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Builds the dashboard overview for the selected competition and current day: competition summary,
    /// current-day info, and live counts (participants, groups, rental chips, finish read-outs and run
    /// results — finished / on-course). Returns a snapshot with <see cref="DashboardInfo.HasSelection"/>
    /// false when no competition is selected.
    /// </summary>
    Task<DashboardInfo> GetDashboardAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// «Перевірка готовності дня»: every problem of the day's data (no group, chip, start time; a chip too small; a group
    /// without a course or with a code no КП has; a relay leg without a course…), errors first. Read from one day
    /// snapshot; <see cref="DayReadiness.Empty"/> with no competition or for an unknown day.
    /// </summary>
    Task<DayReadiness> GetDayReadinessAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// «Довідка → Журнал дій»: the row changes of the newest <paramref name="maxEntries"/> writes to the competition
    /// (from every machine of the network mode), newest first, ids resolved to names. Empty with no competition.
    /// </summary>
    Task<IReadOnlyList<ActionLogItem>> GetActionLogAsync(int maxEntries, CancellationToken cancellationToken = default);

    Task SaveInfoAsync(CompetitionInfo info, CancellationToken cancellationToken = default);

    /// <summary>
    /// The points rules a group or the competition default can point at: the catalogue the results are computed
    /// with (this machine's; the host's on a station), then the competition's own copies of rules that catalogue
    /// does not know (<see cref="PointsRuleChoice.IsCompetitionCopy"/> — made by another instance, or deleted here).
    /// With no competition, the catalogue alone.
    /// </summary>
    Task<IReadOnlyList<PointsRuleChoice>> GetPointsRuleChoicesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Brings the current competition's copy of its points rules up to date with the catalogue — after a rule was
    /// edited on «Очки» (see <see cref="Models.PointsRuleCopies"/>).
    /// </summary>
    Task RefreshPointsRuleCopiesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the participants page offers the roster («Мандатка») view for this competition. True
    /// (the default) with no competition selected, so the page starts in its usual shape.
    /// </summary>
    Task<bool> GetRosterEnabledAsync(CancellationToken cancellationToken = default);

    /// <summary>Turns the roster view on or off, writing only that flag on the competition row.</summary>
    Task SetRosterEnabledAsync(bool enabled, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EventDay>> GetDaysAsync(CancellationToken cancellationToken = default);

    /// <summary>Numbered after the last existing day.</summary>
    Task<EventDay> AddDayAsync(CancellationToken cancellationToken = default);

    Task UpdateDayAsync(EventDay day, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets only the day's default discipline («Вид змагань дня», chosen in «Групи → Загальні налаштування»), on the
    /// day as the database holds it — its date, venue and lock edited elsewhere stay. Returns the day as it now stands,
    /// or null when there is no such day; a closed day refuses (<see cref="DayLockedException"/>).
    /// </summary>
    Task<EventDay?> SetDayDisciplineAsync(Guid dayId, DisciplineId discipline, CancellationToken cancellationToken = default);

    Task DeleteDayAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens or closes the day for editing. A closed («закритий») day still reads, computes, prints
    /// and publishes normally — only writes to its own data are refused, so a finished day can't be
    /// changed by accident while working on another one. Returns the day as it now stands, or null
    /// only when there is no such day — a day already in the requested state is still returned, so a
    /// caller working from a stale copy gets the real state back rather than a silent no-op.
    /// </summary>
    Task<EventDay?> SetDayLockedAsync(Guid dayId, bool locked, CancellationToken cancellationToken = default);

    /// <summary>
    /// Flips the day's lock, deciding the direction from the database rather than from the caller's
    /// copy of the day (which may predate a change made on another page or in another window).
    /// Returns the day as it now stands, or null when there is no such day.
    /// </summary>
    Task<EventDay?> ToggleDayLockedAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes a day's 1-based number to <paramref name="newNumber"/> and renames its files folder
    /// (<c>day{old}</c> → <c>day{new}</c>) to match. The other days keep their numbers — this is a
    /// single-day re-label, not a re-ordering. Returns the updated day, or null when the change is
    /// rejected (number unchanged, out of range, or already used by another day).
    /// </summary>
    Task<EventDay?> ChangeDayNumberAsync(Guid dayId, int newNumber, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ControlPoint>> GetControlPointsAsync(CancellationToken cancellationToken = default);

    /// <summary>Appended to the current day.</summary>
    Task<ControlPoint> AddControlPointAsync(CancellationToken cancellationToken = default);

    Task UpdateControlPointAsync(ControlPoint point, CancellationToken cancellationToken = default);

    Task DeleteControlPointAsync(Guid pointId, CancellationToken cancellationToken = default);

    /// <summary>«Бали за кодом»: gives the current day's controls the points their code stands for
    /// (<see cref="ControlPoint.PointsFromCode"/>) — the ones without points, or with <paramref name="overwrite"/> every
    /// one. Returns how many changed.</summary>
    Task<int> SetControlPointPointsFromCodesAsync(bool overwrite, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the current day's «проблемні КП»: every control whose id is in <paramref name="disabledPointIds"/>
    /// is flagged disabled, the rest are cleared. A disabled control is dropped from the prescribed/allowed
    /// course wherever it is required, so a runner missing it is not penalised (no MP) and a scored control no
    /// longer counts. Returns the number of control points whose flag changed.
    /// </summary>
    Task<int> SetProblematicControlsAsync(
        IReadOnlyCollection<Guid> disabledPointIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// «Віднятий час на перегонах» of the current day, one entry per group in the day's order: the legs its course(s) have and the
    /// legs taken out now. Empty when no day is selected.
    /// </summary>
    Task<IReadOnlyList<NeutralLegsGroup>> GetNeutralLegsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the «віднятий час на перегонах» of the current day's groups in <paramref name="legsByGroup"/> (group id → its legs; an
    /// empty list clears them); the other groups keep theirs. The results recompute from them at once. Returns how many
    /// groups changed.
    /// </summary>
    Task<int> SetNeutralLegsAsync(
        IReadOnlyDictionary<Guid, IReadOnlyList<NeutralLeg>> legsByGroup, CancellationToken cancellationToken = default);

    /// <summary>«Поправка часу станцій» of the day (empty when none or the day is gone).</summary>
    Task<ClockOffsets> GetClockOffsetsAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the day's «поправка часу станцій». Raw read-outs stay; every result, split and export of the day is judged
    /// with the offsets from now on. Refused on a locked day. One undo step.
    /// </summary>
    Task SetClockOffsetsAsync(Guid dayId, ClockOffsets offsets, CancellationToken cancellationToken = default);

    /// <summary>
    /// Imports the control points from a parsed IOF file into the current day. When
    /// <paramref name="replaceAll"/> is true the day's existing points are cleared and fully
    /// replaced; otherwise only codes not already present are appended (existing rows untouched).
    /// </summary>
    Task<ControlPointImportResult> ImportControlPointsAsync(
        IofCourseData data,
        bool replaceAll,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GroupDayRow>> GetGroupDayRowsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Participants per group per day over the whole competition — the numbers for map printing («Кількість
    /// карт»). One row per group that is on at least one day (in the groups' order), each with a count aligned
    /// to <see cref="MapCountsData.Days"/> (null where the group is not on that day), plus a trailing «без групи»
    /// row when some day has members without a group. Empty when no competition is selected.
    /// </summary>
    Task<MapCountsData> GetMapCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// «Варіанти за номерами» for the current day: every number's variation (relay leg numbers «101.2», scatter bibs)
    /// as imported from the course-setting program or typed on «Команди», with its group, the group of the team or
    /// runner holding the number, control order and runner; separately the numbers that should have a variation and
    /// have none (see <see cref="NumberVariantsData.Unassigned"/>), and each group's variations. In the groups' order,
    /// then by number and leg. Empty when no competition/day is selected. Edited through <see cref="SetLegCoursesAsync"/>.
    /// </summary>
    Task<NumberVariantsData> GetNumberVariantsAsync(CancellationToken cancellationToken = default);

    /// <summary>Loads a group's scatter («розсіювання») variants for the current day, in order (Code + raw
    /// course order). Empty when the group has none.</summary>
    Task<IReadOnlyList<CourseVariantRow>> GetCourseVariantsAsync(Guid groupId, CancellationToken cancellationToken = default);

    /// <summary>Replaces a group's scatter variants for the current day with <paramref name="variants"/>
    /// (order = list order). An empty list clears them. Blank-code/blank-order rows are dropped by the service.</summary>
    Task SaveCourseVariantsAsync(Guid groupId, IReadOnlyList<CourseVariantRow> variants, CancellationToken cancellationToken = default);

    /// <summary>Every group regardless of day, ordered by name.</summary>
    Task<IReadOnlyList<Group>> GetGroupsAsync(CancellationToken cancellationToken = default);

    Task UpdateGroupEntryFeeAsync(Guid groupId, decimal? entryFee, CancellationToken cancellationToken = default);

    /// <summary>
    /// Attaches a group to the current day. Reuses an existing group with the same name
    /// (case-insensitive) or creates one, then ensures a settings row exists for the day.
    /// Returns the resulting row (existing one when already attached).
    /// </summary>
    Task<GroupDayRow> AddGroupToDayAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// IOF 3.0 <c>ClassList</c> → the current day's groups («Групи → Імпорт з XML»): a class matched by name (TextKey) to a
    /// group, a missing group created, a group not on the day added to it; an EMPTY birth-year window filled from the
    /// class's <c>minAge</c> / <c>maxAge</c> (a new group with none in the file — from its name), an empty «Етапів» of a
    /// relay group from the class's legs. With <paramref name="apply"/> false nothing is written: the counts for the preview.
    /// </summary>
    Task<IofClassListImport> ImportClassListAsync(
        IReadOnlyList<IofClassEntry> classes, bool apply, CancellationToken cancellationToken = default);

    /// <summary>
    /// IOF 3.0 <c>OrganisationList</c> → regions (<c>NationalRegion</c>) and clubs (any other type): only names not there
    /// yet (TextKey) are added. With <paramref name="apply"/> false nothing is written: the counts for the preview.
    /// </summary>
    Task<IofOrganisationImport> ImportOrganisationsAsync(
        IReadOnlyList<IofOrganisationEntry> organisations, bool apply, CancellationToken cancellationToken = default);

    /// <summary>
    /// The <c>&lt;Event&gt;</c> header of an IOF participant file → what the competition has EMPTY: its name, its start / end
    /// date (the file's, else its races' first / last date), and the date of each day without one (the race of that
    /// number; a file without races dates day 1 by the event). Nothing set is ever overwritten; a closed day is skipped.
    /// With <paramref name="apply"/> false nothing is written: what would be filled — a day the import has yet to create
    /// is counted too.
    /// </summary>
    Task<IofEventFill> FillFromIofEventAsync(IofEventInfo source, bool apply, CancellationToken cancellationToken = default);

    /// <summary>
    /// Attaches every competition group that is not yet on the current day (with blank settings),
    /// then returns the day's full, ordered group set.
    /// </summary>
    Task<IReadOnlyList<GroupDayRow>> PullAllGroupsIntoDayAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// «Змінити порядок груп»: stores the current day's group order (<c>GroupDaySettings.Order</c>) as the order of
    /// <paramref name="groupIdsInOrder"/>. The order is what the groups grid, start/result protocols, the draw and the
    /// online results follow.
    /// </summary>
    Task ReorderDayGroupsAsync(IReadOnlyList<Guid> groupIdsInOrder, CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists an edited group-day row: renames the group (affects all days) and saves the day's
    /// course order, distance, and discipline override. A rename to a name already used by another
    /// group (matched via <see cref="Models.TextKey"/>) merges this group into that one instead — its
    /// participants and day settings move over — and returns true so the caller reloads.
    /// </summary>
    Task<bool> UpdateGroupDayRowAsync(GroupDayRow row, CancellationToken cancellationToken = default);

    /// <summary>
    /// Recomputes every competition group's birth-year window from its name and the competition start
    /// year (the same rule used at group creation, <see cref="Entities.Group.DeriveAgeWindow"/>), and
    /// overwrites the stored bounds. Unlike creation, this deliberately replaces existing windows — it
    /// is the user-triggered "recalculate age limits" action. Returns how many groups were updated.
    /// </summary>
    Task<int> RecalculateGroupAgeWindowsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a group from the current day (deletes its settings row). If the group then has no
    /// settings rows left on any day, the group itself is hard-deleted.
    /// </summary>
    Task RemoveGroupFromDayAsync(Guid settingsId, Guid groupId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Imports the courses from a parsed IOF file as groups on the current day. Each course becomes
    /// a group (matched by name, case-insensitive) whose course order is the file's running control
    /// codes, and whose distance is computed from the day's control-point coordinates.
    ///
    /// When <paramref name="updateExisting"/> is true, groups already on the day are updated with the
    /// file's course order and <b>have their discipline override reset to the day default</b>; groups
    /// not yet on the day are created/attached. When false, existing groups are left untouched and
    /// only courses with no matching group on the day are added.
    /// </summary>
    Task<GroupImportResult> ImportGroupsAsync(
        IofCourseData data,
        bool updateExisting,
        CancellationToken cancellationToken = default);

    /// <summary> Saves a file imported for the current day into that day's folder
    /// (<c>&lt;event&gt;/day{N}</c>), e.g. the IOF XML the courses came from. If a file with the same name and
    /// identical content is already there, nothing is written and the existing path is returned. If the name is
    /// taken by a file with different content, a short content hash is appended to keep both. </summary>
    Task<string?> SaveDayFileAsync(string fileName, byte[] content, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RentalChip>> GetRentalChipsAsync(CancellationToken cancellationToken = default);

    /// <summary>Blank; competition-level.</summary>
    Task<RentalChip> AddRentalChipAsync(CancellationToken cancellationToken = default);

    /// <summary>A change onto an existing number is ignored — numbers stay unique per competition.</summary>
    Task UpdateRentalChipAsync(RentalChip chip, CancellationToken cancellationToken = default);

    Task DeleteRentalChipAsync(Guid chipId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Maps each chip number that is assigned to one or more participants (on any day) to the
    /// comma-separated full names of those participants, deduplicated and in display order. Chips
    /// nobody holds are absent from the map. Keyed case-insensitively on the trimmed chip number, so a
    /// rental chip can look its holders up directly. Lets the rental-chip grid show who holds each chip.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> GetRentalChipHoldersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Like <see cref="GetRentalChipHoldersAsync"/> but split by day: for each held chip, the holder's full
    /// name on every competition day (aligned with the returned day list; empty when free that day). Lets
    /// the rental-chip grid show one "assigned to" column per day, so a chip passed from one runner to
    /// another between days reads clearly.
    /// </summary>
    Task<RentalChipHoldersByDay> GetRentalChipHoldersByDayAsync(CancellationToken cancellationToken = default);

    /// <summary>«Здача чіпів»: every rental chip with its return mark and who had it on each day.</summary>
    Task<ChipReturnList> GetChipReturnsAsync(CancellationToken cancellationToken = default);

    /// <summary>Takes back the chip with this number and says what it was; a chip outside the base changes nothing.</summary>
    Task<ChipReturnResult> ReturnChipAsync(string number, CancellationToken cancellationToken = default);

    /// <summary>Marks the chips as handed back now (one already back keeps its time) or takes the mark off.</summary>
    Task<int> SetChipsReturnedAsync(IReadOnlyList<Guid> chipIds, bool returned, CancellationToken cancellationToken = default);

    /// <summary>Returns how many were deleted.</summary>
    Task<int> ClearRentalChipsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a contiguous range of rental chips numbered from <paramref name="startNumber"/> (e.g.
    /// 100 chips from "9007400"). Numeric increment preserves the start's digit width (leading
    /// zeros). Numbers already present are skipped, never duplicated; the note is applied to the
    /// chips that are added.
    /// </summary>
    Task<RentalChipBulkResult> AddRentalChipRangeAsync(
        string startNumber,
        int count,
        string note,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Imports the chip numbers from a parsed readout file into the rental-chip database. Adds each
    /// distinct number that is not already present (existing chips are left untouched and nothing is
    /// removed); the note is applied to the chips that are added.
    /// </summary>
    Task<RentalChipImportResult> ImportRentalChipsAsync(
        ChipReadData data,
        string note,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds the given rental chips (number + note each) to the rental database — the chip-scanning dialog's
    /// «file every scanned rental chip under its type's note». A number already present is skipped and keeps
    /// its own note; blank and repeated numbers are collapsed.
    /// </summary>
    Task<RentalChipBulkResult> AddRentalChipsAsync(
        IReadOnlyList<(string Number, string Note)> chips,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Region>> GetRegionsAsync(CancellationToken cancellationToken = default);

    /// <summary>The Regions page "+ add" row.</summary>
    Task<Region> AddRegionRowAsync(CancellationToken cancellationToken = default);

    /// <summary>Reuses a same-name (case-insensitive) region or creates one. Blank name ⇒ null.</summary>
    Task<Region?> AddRegionAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>A rename onto an existing name is ignored — names stay unique per competition.</summary>
    Task UpdateRegionAsync(Region region, CancellationToken cancellationToken = default);

    /// <summary>Clears the region from any participant referencing it first.</summary>
    Task DeleteRegionAsync(Guid regionId, CancellationToken cancellationToken = default);

    /// <summary>Across the whole competition; regions with no participants map to 0.</summary>
    Task<IReadOnlyDictionary<Guid, int>> GetRegionParticipantCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>Competition-level, independent of any day. Null clears it.</summary>
    Task SetParticipantRegionAsync(Guid participantId, Guid? regionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Club>> GetClubsAsync(CancellationToken cancellationToken = default);

    /// <summary>The Clubs page "+ add" row.</summary>
    Task<Club> AddClubRowAsync(CancellationToken cancellationToken = default);

    /// <summary>Reuses a same-name (case-insensitive) club or creates one. Blank name ⇒ null.</summary>
    Task<Club?> AddClubAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>A rename onto an existing name is ignored — names stay unique per competition.</summary>
    Task UpdateClubAsync(Club club, CancellationToken cancellationToken = default);

    /// <summary>Clears the club from any participant referencing it first.</summary>
    Task DeleteClubAsync(Guid clubId, CancellationToken cancellationToken = default);

    /// <summary>Across the whole competition.</summary>
    Task<IReadOnlyDictionary<Guid, int>> GetClubParticipantCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>Competition-level, independent of any day. Null clears it.</summary>
    Task SetParticipantClubAsync(Guid participantId, Guid? clubId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Dussh>> GetDusshesAsync(CancellationToken cancellationToken = default);

    /// <summary>The ДЮСШ page "+ add" row.</summary>
    Task<Dussh> AddDusshRowAsync(CancellationToken cancellationToken = default);

    /// <summary>Reuses a same-name (case-insensitive) school or creates one. Blank name ⇒ null.</summary>
    Task<Dussh?> AddDusshAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>A rename onto an existing name is ignored — names stay unique per competition.</summary>
    Task UpdateDusshAsync(Dussh dussh, CancellationToken cancellationToken = default);

    /// <summary>Clears the school from any participant referencing it first.</summary>
    Task DeleteDusshAsync(Guid dusshId, CancellationToken cancellationToken = default);

    /// <summary>Across the whole competition.</summary>
    Task<IReadOnlyDictionary<Guid, int>> GetDusshParticipantCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>Competition-level, independent of any day. Null clears it.</summary>
    Task SetParticipantDusshAsync(Guid participantId, Guid? dusshId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ParticipantDayRow>> GetParticipantDayRowsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the roster ("Мандатка"): one row per competition participant with a cell per day,
    /// aggregating membership and per-day group across every day. Independent of the current day.
    /// </summary>
    Task<IReadOnlyList<ParticipantRosterRow>> GetParticipantRosterAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a new, blank participant and attaches it to the current day, assigning the day's first
    /// group (a member always has a group). Returns the resulting row, or null when the day has no
    /// groups yet (a participant cannot be added without a group to put them in).
    /// </summary>
    Task<ParticipantDayRow?> AddParticipantToDayAsync(CancellationToken cancellationToken = default);

    /// <summary> Creates a new, blank participant who runs on the session's current day with no group yet («без
    /// групи»; no link when that day is closed). Used by the roster ("Мандатка") add: the other days show the
    /// participant as a non-member and are assigned by picking a group in the roster's per-day columns. Returns the
    /// new participant's roster row. </summary>
    Task<ParticipantRosterRow?> AddRosterParticipantAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists an edited participant-day row: saves the participant identity fields (affecting all
    /// days; a number colliding with another participant is ignored) and the day's group, chip and
    /// team. A chip colliding with another participant on the same day is ignored (the previous value
    /// is kept); both revert on the next reload.
    /// </summary>
    Task UpdateParticipantDayRowAsync(ParticipantDayRow row, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a participant from a day (deletes its link row). If the participant then has no links
    /// left on any day, the participant itself is hard-deleted.
    /// </summary>
    Task RemoveParticipantFromDayAsync(Guid linkId, Guid participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Merges two entries of one person: <paramref name="mergeId"/> is deleted, the days only it ran move to
    /// <paramref name="keepId"/> with everything on them (group, chip, start, status, relay leg …), a day both ran keeps
    /// the kept one's entry, and the kept one's blank fields, additional fields and discounts are filled from it. Nothing
    /// the kept one has is overwritten. Every day of the merged one must be open. Tracked writes — one undo step.
    /// </summary>
    Task<ParticipantMergeResult> MergeParticipantsAsync(Guid keepId, Guid mergeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Hard-deletes a participant entirely (and all their day links), regardless of how many days they
    /// run. Used by the roster ("Мандатка") delete, where a participant may run on zero days and so has
    /// no link to remove. A no-op when the participant does not exist.
    /// </summary>
    Task DeleteParticipantAsync(Guid participantId, CancellationToken cancellationToken = default);

    /// <summary>How many days the participant runs on — 1 means removing them from that day deletes them.</summary>
    Task<int> CountParticipantDaysAsync(Guid participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Another participant already holding <paramref name="number"/> (bibs are unique per competition — a save drops
    /// a colliding number), with the number this participant keeps; null when it is free.
    /// </summary>
    Task<NumberConflict?> FindNumberConflictAsync(Guid participantId, string number, CancellationToken cancellationToken = default);

    /// <summary>
    /// Another group already named <paramref name="name"/> (the same TextKey — a look-alike counts): renaming onto it
    /// merges the two groups for good (<see cref="UpdateGroupDayRowAsync"/>). Null when the name is free.
    /// </summary>
    Task<GroupNameClash?> FindGroupNameClashAsync(Guid groupId, string name, CancellationToken cancellationToken = default);

    /// <summary>Every (day, group) whose discipline requires participant fields, with those field keys.</summary>
    Task<IReadOnlyList<RequiredFieldsEntry>> GetRequiredFieldsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a participant's group on a specific day (roster edit). Creates the day link when missing
    /// (joining the day); passing a null group clears the assignment but keeps the membership.
    /// Returns the id of the affected link (the new or existing one).
    /// </summary>
    Task<Guid> SetParticipantDayGroupAsync(Guid participantId, Guid dayId, Guid? groupId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a participant's chip on a specific day (roster edit). A chip colliding with another participant on the same day is ignored (the
    /// previous value is kept; the cell reverts on the next reload), keeping chips unique per day.
    /// </summary>
    Task SetParticipantDayChipAsync(Guid participantId, Guid dayId, string chip, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the chip on many participant-day links at once, in a single transaction (used by bulk chip
    /// assignment, which only hands out unused chips, so there is no collision check). Each tuple is
    /// (participantId, dayId, chip); a missing link is skipped. Returns how many links were updated.
    /// </summary>
    Task<int> SetParticipantDayChipsBatchAsync(
        IReadOnlyList<(Guid ParticipantId, Guid DayId, string Chip)> assignments,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies the participants of one day onto another («Копіювання учасників з дня в день»). Only people
    /// missing from the target day are added — anyone already there keeps their existing record untouched.
    /// The group always travels (and is added to the target day when absent there); the chip, per-day
    /// payment (note + raised-fee flag), start time and «поза конкурсом» flag each travel only when the
    /// request opts in. A chip already taken on the target day is dropped so chips stay unique per day.
    /// Throws <see cref="DayLockedException"/> when the TARGET day is closed (the source is only
    /// read, so a closed day may still be copied FROM). Returns the counts for the caller's report.
    /// </summary>
    Task<CopyParticipantsResult> CopyParticipantsBetweenDaysAsync(
        CopyParticipantsRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the start number (competition-level) on many participants at once, in a single transaction.
    /// Used by bulk number assignment so the whole batch persists together instead of through overlapping
    /// per-row autosaves. Each tuple is (participantId, number text). Returns how many were updated.
    /// </summary>
    Task<int> SetParticipantNumbersBatchAsync(
        IReadOnlyList<(Guid ParticipantId, string Number)> assignments,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// No uniqueness rule, so it is stored directly. A null time clears it.
    /// </summary>
    Task SetParticipantDayStartTimeAsync(Guid participantId, Guid dayId, TimeSpan? startTime, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a participant's "out of competition" (поза конкурсом) flag on a specific day (roster edit).
    /// </summary>
    Task SetParticipantDayOutOfCompetitionAsync(Guid participantId, Guid dayId, bool outOfCompetition, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets (or clears, when null) a judge's manual finish-status override for a participant on a day,
    /// persisted on the participant-day link so it survives the chip being re-read. The override wins
    /// over the status computed from the read-out.
    /// </summary>
    Task SetParticipantDayResultStatusAsync(Guid participantId, Guid dayId, FinishStatus? status, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets (or clears, when null) a judge's «бонус» points correction for a participant on a point-scoring
    /// day, persisted on the participant-day link. Added to the computed «Бали»; may be positive or
    /// negative. For a rogaine team the correction applied to the team total is the smallest entered bonus
    /// among its members (see the scoring pass).
    /// </summary>
    Task SetParticipantDayBonusAsync(Guid participantId, Guid dayId, int? bonus, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a participant's payment («Оплата») for one day, persisted on the participant-day link. Only
    /// meaningful while the competition is in per-day payment mode
    /// (<see cref="Entities.CompetitionInfo.PaymentPerDay"/>); the competition-level payment lives on the
    /// participant and is saved with the row. Has its own writer so the debounced row save can't wipe it.
    /// </summary>
    Task SetParticipantDayPaymentAsync(Guid participantId, Guid dayId, string payment, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets whether a participant is charged the raised (late) entry fee on one day, persisted on the
    /// participant-day link. Only meaningful while the competition is in per-day payment mode
    /// (<see cref="Entities.CompetitionInfo.PaymentPerDay"/>); outside it the flag is competition-level
    /// (<see cref="SetParticipantPaysRaisedFeeAsync"/>). Has its own writer so the debounced row save
    /// can't wipe it.
    /// </summary>
    Task SetParticipantDayRaisedFeeAsync(Guid participantId, Guid dayId, bool paysRaisedFee, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts how many participants carry a non-blank payment value in the mode currently in force — the
    /// number a switch of <see cref="Entities.CompetitionInfo.PaymentPerDay"/> would redistribute. Lets the
    /// UI say «Зачеплено N учасників» before asking for confirmation.
    /// </summary>
    Task<int> CountParticipantsWithPaymentAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Switches the competition between "one payment for the whole competition" and "a payment per day",
    /// migrating every participant's stored value across in one transaction.
    ///
    /// Turning it ON spreads each participant's single payment over the days they run, in proportion to
    /// each day's share of their total fee (equal shares when the total is 0); the last day absorbs the
    /// rounding remainder so the parts add back up exactly. A value that is not a number goes to the first
    /// day as text. Turning it OFF sums the per-day numbers back into the single value (a non-numeric
    /// per-day value wins as text). Neither direction clears the source column, so switching back and forth
    /// never loses what the user typed. No-op when the mode already matches.
    /// </summary>
    Task SetPaymentPerDayAsync(bool paymentPerDay, CancellationToken cancellationToken = default);

    /// <summary>
    /// Computes the run results for one day from the finish read-outs, keyed by participant id. Used by
    /// the participant tables to refresh the result columns (and re-ranked places) in-memory after a
    /// status edit, without reloading the whole grid.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ParticipantDayResult>> GetDayResultsByParticipantAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary> Gathers the results-protocol data for one day: every group that runs on the day, with its
    /// course metadata (length, control count, time limit) and its participant rows carrying the computed
    /// result. Groups follow the day grid order; rows are unsorted (the protocol builder orders them).
    /// </summary>
    Task<ResultProtocolData> GetResultProtocolDataAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>The current day's team rankings («Рогейн → Заліки»): every group's own and the additional ones.</summary>
    Task<TeamRankingsData> GetTeamRankingsAsync(CancellationToken cancellationToken = default);

    /// <summary>Changes the current day's rankings: groups counted in them, «Очки за заліком», deleted ones.</summary>
    Task ChangeTeamRankingsAsync(TeamRankingChanges changes, CancellationToken cancellationToken = default);

    /// <summary>Adds an additional ranking (an unknown id) or renames it; nothing is written for a blank or taken name.</summary>
    Task<TeamRankingNameResult> SaveTeamRankingNameAsync(Guid rankingId, string name, CancellationToken cancellationToken = default);

    /// <summary>Moves an additional ranking up (−1) or down (+1) among the additional ones.</summary>
    Task MoveTeamRankingAsync(Guid rankingId, int offset, CancellationToken cancellationToken = default);

    /// <summary>The change that gives the current day the rankings of another day (for the groups it runs); not applied —
    /// the caller shows it first.</summary>
    Task<TeamRankingChanges> CopyTeamRankingsFromDayAsync(Guid sourceDayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a day's saved results-protocol template (orientation, ordered/visible columns, header text),
    /// or null when the day has no template yet — the caller then seeds it from the app-level default. The
    /// template is stored per day in the event database, so each day can have its own protocol layout.
    /// </summary>
    Task<ResultProtocolSettings?> GetResultProtocolSettingsAsync(Guid dayId, CancellationToken cancellationToken = default);

    Task SaveResultProtocolSettingsAsync(Guid dayId, ResultProtocolSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gathers the participant-statement («відомість») data for the given participants: their identity fields
    /// plus the per-day membership fields (group, chip). When <paramref name="dayId"/> is set, the per-day
    /// fields come from that day; when it is null (roster scope), the distinct across-days values are joined
    /// with " / " (matching the roster's collapsed cells). Own vs rental chip and the chip sort key are
    /// resolved against the competition's rental-chip pool. Only the requested participants are returned (in no
    /// particular order — the builder sorts by chip).
    /// </summary>
    Task<StatementData> GetStatementDataAsync(Guid? dayId, IReadOnlyList<Guid> participantIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the competition-level saved participant-statement template (orientation, ordered/visible columns,
    /// header text), or null when the competition has no template yet — the caller then seeds it from the
    /// app-level default.
    /// </summary>
    Task<StatementSettings?> GetStatementSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveStatementSettingsAsync(StatementSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Flags the given participants as «statement printed»: sets the Bool field
    /// <see cref="CustomField.StatementPrintedKey"/> to "1" on each, creating that user field (labelled
    /// <paramref name="fieldLabel"/>) when the competition does not have it yet. Returns whether it was created,
    /// so the page knows to show the new column.
    /// </summary>
    Task<StatementPrintedMark> MarkStatementPrintedAsync(
        IReadOnlyList<Guid> participantIds, string fieldLabel, CancellationToken cancellationToken = default);

    /// <summary>The chip-scanning dialog's saved set-up for this competition; null when it was never saved.</summary>
    /// <summary>
    /// The raw data of an IOF 3.0 export («Експорт IOF XML»): for each of <paramref name="dayIds"/> (one, or several in
    /// one file) the day's result protocol data with every runner's splits (<see cref="IofListKind.ResultList"/>) or its
    /// start protocol data (<see cref="IofListKind.StartList"/>), the groups' strategy answers and the runners' extras;
    /// for several days of results also the summary data and settings. Empty when no competition is open.
    /// </summary>
    Task<IofExportData> GetIofExportDataAsync(IReadOnlyList<Guid> dayIds, IofListKind kind, CancellationToken cancellationToken = default);

    /// <summary>
    /// The raw data of the day's IOF 3.0 <c>CourseData</c> («Групи → Експорт дистанцій (IOF XML)»): its control points,
    /// and per group of the day its course or named courses with the numbers assigned to them. Empty when no competition
    /// is open or the day is unknown.
    /// </summary>
    Task<IofCourseExportData> GetIofCourseExportDataAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The raw data of the day's MOP 2.0 document (live results to liveresultat / OResults): the day's groups with their
    /// leg controls, every runner in a group with their result, start, splits and club / region, the relay teams, and
    /// the id sets MOP ids are assigned over. With <paramref name="previousDays"/> an individual runner also carries the
    /// total of the earlier days the summary counts. Empty when no competition is open or the day is unknown.
    /// </summary>
    Task<Models.Mop.MopExportData> GetMopExportDataAsync(
        Guid dayId, bool previousDays = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// The competition on a MOP server (id, password, organisation source) — the open competition's own; new settings
    /// (organisation null = as the IOF export) when none are stored or no competition is open.
    /// </summary>
    Task<Models.Mop.MopCompetitionSettings> GetMopCompetitionSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveMopCompetitionSettingsAsync(Models.Mop.MopCompetitionSettings settings, CancellationToken cancellationToken = default);

    /// <summary>The «Експорт IOF XML» page's saved options; null when none are stored yet.</summary>
    Task<IofExportSettings?> GetIofExportSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveIofExportSettingsAsync(IofExportSettings settings, CancellationToken cancellationToken = default);

    Task<ChipScanSettings?> GetChipScanSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveChipScanSettingsAsync(ChipScanSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gathers the start-protocol data for one day: every group that runs on the day with its members, each
    /// carrying its drawn start time (<see cref="ParticipantDay.StartTime"/>) and identity fields. Groups
    /// follow the day grid order; rows are unsorted (the start-protocol builder orders/groups them by kind).
    /// </summary>
    Task<StartProtocolData> GetStartProtocolDataAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a day's saved start-protocol template for a kind, or null when the (day, kind) has no template
    /// yet — the caller then seeds it from the kind's built-in default. Stored per day + kind in the event
    /// database.
    /// </summary>
    Task<StartProtocolSettings?> GetStartProtocolSettingsAsync(Guid dayId, StartProtocolKind kind, CancellationToken cancellationToken = default);

    Task SaveStartProtocolSettingsAsync(Guid dayId, StartProtocolKind kind, StartProtocolSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a day's saved start-draw settings for a draw page (the values last entered there), or null when
    /// the (day, kind) has nothing stored yet — the caller then keeps its defaults. Stored per day + kind in
    /// the event database.
    /// </summary>
    Task<DrawSettings?> GetDrawSettingsAsync(Guid dayId, DrawSettingsKind kind, CancellationToken cancellationToken = default);

    Task SaveDrawSettingsAsync(Guid dayId, DrawSettingsKind kind, DrawSettings settings, CancellationToken cancellationToken = default);

    /// <summary> Gathers the multi-day summary («Підсумковий залік») data: every competition day, and every
    /// group with its members and each member's per-day computed result. The summary builder aggregates and
    /// ranks. </summary>
    Task<SummaryProtocolData> GetSummaryProtocolDataAsync(CancellationToken cancellationToken = default);

    /// <summary>Null when none is stored yet.</summary>
    Task<SummaryProtocolSettings?> GetSummaryProtocolSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveSummaryProtocolSettingsAsync(SummaryProtocolSettings settings, CancellationToken cancellationToken = default);

    /// <summary>The competition's overall team standings (загальнокомандний залік), each standing's days in step with the
    /// competition's (a new day added counted). An empty set when none is stored.</summary>
    Task<TeamStandingsSettings> GetTeamStandingsSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveTeamStandingsSettingsAsync(TeamStandingsSettings settings, CancellationToken cancellationToken = default);

    /// <summary>What a team standing is added up from (<see cref="ITeamStandingsBuilder"/>): the given days' groups with the
    /// results the protocols print, the people with their region / club / ДЮСШ and «№ команди», the groups, the officials.</summary>
    Task<TeamStandingsData> GetTeamStandingsDataAsync(IReadOnlyCollection<Guid> dayIds, CancellationToken cancellationToken = default);

    /// <summary>The standings with «Публікувати онлайн», each over all its counted days (<see cref="OnlineTeamStandings"/>);
    /// <see cref="OnlineTeamStandings.Empty"/> when none is published.</summary>
    Task<OnlineTeamStandings> GetOnlineTeamStandingsAsync(CancellationToken cancellationToken = default);

    /// <summary> Gathers the split-export data for one day: every group that runs on the day, with its course
    /// metadata, discipline layout (ordered set-course vs scored) and its participant rows — each carrying the
    /// discipline-built <see cref="SplitsView"/> (the passage/splits) and the computed result. Only members
    /// whose chip was read on the day are included (no read-out ⇒ no splits to show). Groups follow the day
    /// grid order; rows are unsorted (the builder orders them placed-first). </summary>
    Task<SplitExportData> GetDaySplitsExportDataAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gathers the start-draw (жеребкування) preparation data for one day: every group that runs on the
    /// day with its members and the first control point of its course, plus each member's region, club and
    /// team (the attributes the draw can keep apart). Members carry their participant-day link id so the
    /// drawn start time can be written straight back.
    /// </summary>
    Task<DrawPrepData> GetDrawPrepDataAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the drawn start times back onto the day's participant-day links in one batch. Each
    /// assignment is (link id → start time); a missing link is skipped. Returns how many links were
    /// updated.
    /// </summary>
    Task<int> SaveDrawStartTimesAsync(IReadOnlyList<DrawStartAssignment> assignments, CancellationToken cancellationToken = default);

    /// <summary>
    /// What a seeding or a pursuit of the day <paramref name="dayId"/> is built on: every runner's result (status, ranking
    /// time, «Очки», place and group) on each of <paramref name="earlierDayIds"/> (days numbered below the drawn one) and on
    /// the previous day, plus the value of the number field <paramref name="fieldKey"/> (null = none). Read-only.
    /// </summary>
    Task<DrawStandings> GetDrawStandingsAsync(
        Guid dayId, IReadOnlyList<Guid> earlierDayIds, string? fieldKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// «Масовий старт»: every group that runs on the day with its runner (relay: team) count, the start its runners
    /// have now and — for a relay group — its legs, mass start and restart times.
    /// </summary>
    Task<MassStartData> GetMassStartDataAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies a mass start to the given groups of the day: every runner of a group gets the group's start time. In
    /// a relay group the leg-1 runners (and runners on no leg) get it, and the group's mass start and restart times
    /// (Р-27, Р-29) are replaced by the assignment's; later legs keep starting at the handoff. A group no longer on
    /// the day is skipped. Refused on a closed day.
    /// </summary>
    Task<MassStartResult> ApplyMassStartAsync(Guid dayId, IReadOnlyList<MassStartAssignment> groups, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gathers the data for the manual start-order editor on one day: every group that runs on the day with
    /// its members carrying their current start time (and display fields), ordered by start time. The editor
    /// re-orders members within a group and re-hands out the same set of start minutes in the new order.
    /// </summary>
    Task<StartOrderData> GetStartOrderDataAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gathers the data for the «Швидке зняття» (quick withdrawal) editor on one day: every participant on
    /// the day keyed by start number, carrying whether their chip has already been read (which forbids DNS)
    /// and their current manual status override. The editor resolves a typed number to a competitor and sets
    /// a status override on each.
    /// </summary>
    Task<QuickWithdrawalData> GetQuickWithdrawalDataAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary> Loads the current day's finish-read log (ordered by sequence), each row resolved against the
    /// day's participants so a known chip carries its holder's number, full name and group. </summary>
    Task<IReadOnlyList<FinishReadoutRow>> GetFinishReadoutRowsAsync(CancellationToken cancellationToken = default, Guid? forDayId = null);

    /// <summary>
    /// The current day's (or <c>forDayId</c>'s — the finish auto-read's own day) finish-read log (the rows of
    /// <see cref="GetFinishReadoutRowsAsync"/>) plus the finish
    /// desk's head count — runners read out, still on course, unknown chips — computed from the same read.
    /// </summary>
    Task<FinishReadoutLog> GetFinishReadoutLogAsync(CancellationToken cancellationToken = default, Guid? forDayId = null);

    /// <summary>
    /// True when the current day scores points — its default discipline is point-scoring (rogaine), or
    /// any group on the day overrides to one. Drives the finish-read log's optional «Бали» column.
    /// </summary>
    Task<bool> CurrentDayUsesScoreAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Builds the passage/splits view for one logged read-out (by its id) on the current day, comparing
    /// what the chip punched against the holder's prescribed course. The shape is discipline-specific
    /// (ordered for a set course, scored for the free-choice formats — see <see cref="SplitsView"/>).
    /// Returns null when no day is selected, the readout is unknown, or its chip is not held by anyone
    /// on the day (an unrecognised read has no course to compare against).
    /// </summary>
    Task<SplitsView?> GetFinishSplitsAsync(Guid readoutId, CancellationToken cancellationToken = default, Guid? forDayId = null);

    /// <summary>
    /// Builds a ready-to-print split printout for one logged read-out (by its id) on the current day: the
    /// runner's header (name, number, chip, group, result, status) plus the course passage in order,
    /// wrapping the same <see cref="SplitsView"/> the panel shows. Used by the finish-read print action.
    /// Returns null when no day is selected or the readout is unknown; an unrecognised chip still prints
    /// its raw passage (no holder header).
    /// <paramref name="reprint"/> false (the slip printed as the chip reads out) places the runner among the
    /// read-outs logged up to this one; true (a slip printed again later) among every read-out logged so far.
    /// </summary>
    Task<SplitPrintDocument?> GetSplitPrintDocumentAsync(Guid readoutId, bool reprint = false, CancellationToken cancellationToken = default, Guid? forDayId = null);

    /// <summary> Imports parsed read-out records into the current day's finish log. Append-only: each record
    /// that is not already logged (by content — chip + start/finish + punches) is added; identical records
    /// already present are skipped, so re-reading the same file never doubles rows. Duplicates of a chip with
    /// different content are kept. Skipped records are still reported back (with the id of the row they
    /// duplicate) so the caller can act on a re-read — e.g. print the slip again — without a second row. </summary>
    Task<FinishReadoutImportResult> ImportFinishReadoutsAsync(ChipReadData data, CancellationToken cancellationToken = default, Guid? forDayId = null);

    /// <summary>How many records of <paramref name="data"/> <see cref="ImportFinishReadoutsAsync"/> on day
    /// <paramref name="dayId"/> would skip — already logged, or repeated within the file (the same content key). Reads only;
    /// 0 with no competition.</summary>
    Task<int> CountKnownFinishReadoutsAsync(ChipReadData data, Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>Returns how many rows were removed.</summary>
    Task<int> ClearFinishReadoutsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads everything the finish-read edit modal needs for one logged read-out (by its id) on the
    /// current day: its current chip, start/finish times, punches and effective status, plus the day's
    /// participants the chip can be reassigned to (with the current holder, when any, pre-selected).
    /// Returns null when no day is selected or the read-out is unknown.
    /// </summary>
    Task<FinishReadoutEditData?> GetFinishReadoutEditAsync(Guid readoutId, CancellationToken cancellationToken = default, Guid? forDayId = null);

    /// <summary>
    /// Saves an edited read-out: its chip, start/finish times, punches and manual status override, and —
    /// when <see cref="FinishReadoutEdit.ReassignToParticipantId"/> is set — (re)assigns the read-out's
    /// chip to that participant on the current day, taking it from any previous holder. A no-op when no
    /// day is selected or the read-out is unknown.
    /// </summary>
    Task UpdateFinishReadoutAsync(FinishReadoutEdit edit, CancellationToken cancellationToken = default, Guid? forDayId = null);

    /// <summary>
    /// Finds the participant who already holds <paramref name="chip"/> on <paramref name="dayId"/>,
    /// other than <paramref name="excludeParticipantId"/>. Returns that participant's full name (for a
    /// reassignment prompt), or null when the chip is free (or only held by the excluded participant).
    /// A blank chip is always free.
    /// </summary>
    Task<string?> FindChipHolderAsync(Guid dayId, string chip, Guid excludeParticipantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a participant's chip on a specific day, taking it away from any OTHER participant who held
    /// the same chip that day (their chip is cleared). The caller is expected to have already confirmed
    /// the reassignment with the user. Returns
    /// the participant id whose chip was cleared (the previous holder), or null when none.
    /// </summary>
    Task<Guid?> ReassignParticipantDayChipAsync(Guid participantId, Guid dayId, string chip, CancellationToken cancellationToken = default);

    /// <summary>
    /// Swaps two participants' chips on one day: <paramref name="participantId"/> takes
    /// <paramref name="chip"/> and the participant who held it gets <paramref name="previousChip"/>
    /// (the chip the first one had). Only meaningful when both are members of the day and someone else
    /// really holds the chip; a no-op otherwise. Returns the other participant's id when the swap
    /// happened, null when it did not.
    /// </summary>
    Task<Guid?> SwapParticipantDayChipsAsync(Guid participantId, Guid dayId, string chip, string previousChip, CancellationToken cancellationToken = default);

    /// <summary>
    /// Toggles a chip number's presence in the rental-chip database: adds it when absent, removes it
    /// when present (matched case-insensitively on the trimmed number). Returns true when the chip is
    /// now in the database (was added), false when it was removed (or the number was blank).
    /// </summary>
    Task<bool> ToggleRentalChipAsync(string number, CancellationToken cancellationToken = default);

    /// <summary>id + name, for the in-cell group dropdown.</summary>
    Task<IReadOnlyList<GroupDayRow>> GetGroupsForDayAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a participant's identity fields only (surname, name, number, rank, coach, birth date),
    /// used by the roster ("Мандатка") view where there is no single day. A number colliding with
    /// another participant is ignored (the previous value is kept; the row reverts on the next reload).
    /// </summary>
    Task UpdateParticipantIdentityAsync(ParticipantRosterRow row, CancellationToken cancellationToken = default);

    /// <summary>
    /// Imports a parsed UOF participant file into the current competition. Each athlete becomes a
    /// competition-level participant with a per-day link (<c>ParticipantDay</c>) for every day their
    /// <c>ProgEvent</c> lists; days that do not yet exist are created. Regions, clubs, sports schools
    /// (ДЮСШ) and groups referenced by the file are created on demand (case-insensitive), and groups
    /// are attached to the days their members run. The competition organiser is set from the file's
    /// <c>&lt;Orgs&gt;</c> value when present.
    ///
    /// When <paramref name="clearFirst"/> is true the participant database (participants + all day
    /// links + relay teams) is wiped before importing, so the file becomes the full roster. When false, an athlete
    /// matching an existing one by non-blank FOU code is updated in place (idempotent re-import);
    /// others are added.
    ///
    /// <paramref name="scope"/> selects how rows map to days. The default
    /// (<see cref="ParticipantImportScope.AllDays"/>) uses the file's day info. In
    /// <see cref="ParticipantImportMode.CurrentDayOnly"/> the file's day info is ignored and every
    /// athlete is entered on the active session day, matched to existing participants by the scope's
    /// link field, and <paramref name="clearFirst"/> then clears only that day's links and relay teams
    /// (not the whole roster).
    /// </summary>
    Task<ParticipantImportResult> ImportParticipantsAsync(
        UofParticipantData data,
        bool clearFirst,
        ParticipantImportScope scope,
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// After <see cref="ImportParticipantsAsync"/> (same <paramref name="data"/> and <paramref name="scope"/>): the days
    /// the file's relay rows went on that now have relay teams but whose own type is not the relay — only their relay
    /// groups run it. Open, existing days only, by number.
    /// </summary>
    Task<IReadOnlyList<RelayDaySwitch>> GetRelayDaySwitchesAsync(
        UofParticipantData data, ParticipantImportScope scope, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes the day a relay day without changing what any group runs: a group on the former day type keeps it as its
    /// own, a group that ran the built-in relay by its own type now follows the day. Returns the updated day (null when
    /// no competition is open or the day is gone); a day that already runs a relay is left as it is.
    /// </summary>
    Task<EventDay?> SwitchDayToRelayAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Duplicate check for a <see cref="ParticipantImportMode.CurrentDayOnly"/> import, run before it: the rows
    /// the link field would add as new participants although an athlete with the same full name already ran
    /// in the same group on another day (or is on the target day and <paramref name="clearFirst"/> keeps it).
    /// Empty for an all-days import. The user's merge choices go back via
    /// <see cref="ParticipantImportScope.WithMergeInto"/>.
    /// </summary>
    Task<IReadOnlyList<ImportDuplicateCase>> FindImportDuplicatesAsync(
        UofParticipantData data,
        bool clearFirst,
        ParticipantImportScope scope,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// What an all-days import (keeping the current roster) would do, for the user to confirm row by row: the
    /// rows that add an athlete, the rows that update one — matched by FOU code like the import itself — with the
    /// fields that would change (a blank chip in the file never counts: it keeps the stored one), and the athletes
    /// the file no longer lists. Empty for a day-scoped import or with no competition.
    /// </summary>
    Task<ImportPreview> PreviewParticipantImportAsync(
        UofParticipantData data,
        ParticipantImportScope scope,
        CancellationToken cancellationToken = default);

    /// <summary>The settings of a (plugin) discipline on a day: definitions plus effective values (saved, else
    /// default; day-scoped from the day, competition-scoped from the competition, Р-11). Null with no competition.</summary>
    Task<DisciplineSettingsData?> GetDisciplineSettingsAsync(Guid dayId, DisciplineId disciplineId, CancellationToken cancellationToken = default);

    /// <summary>The disciplines in use on a day: its default plus every group override, distinct.</summary>
    Task<IReadOnlyList<DisciplineId>> GetDayDisciplinesAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>The competition's own copy of its plugins' names (<see cref="CompetitionInfo.PluginsJson"/>) — for
    /// «Потрібен плагін» when the plugin is not installed here. Empty with no competition.</summary>
    Task<IReadOnlyList<PluginNameCopy>> GetPluginNameCopiesAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves a discipline's settings; values are coerced to each setting's type and split by scope.</summary>
    Task SaveDisciplineSettingsAsync(Guid dayId, DisciplineId disciplineId, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken = default);

    // ── Plugin reports (Р-63…Р-66)

    /// <summary>A switched-on plugin report's settings with their values for the day (<paramref name="dayId"/>; null
    /// for a competition report — then only the competition-wide values). Null without a competition or report.</summary>
    Task<PluginReportSettingsData?> GetPluginReportSettingsAsync(string reportId, Guid? dayId, CancellationToken cancellationToken = default);

    /// <summary>Saves a plugin report's settings (day-scoped values to the day's row, the rest once per competition).</summary>
    Task SavePluginReportSettingsAsync(string reportId, Guid? dayId, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken = default);

    /// <summary>Builds a plugin report for a day (a day report) or the whole competition (<paramref name="dayId"/>
    /// ignored): the plugin gets the computed results, the document comes back laid out like a protocol (header,
    /// officials, footer) — for the page's preview and the Word export. A plugin exception comes back as
    /// <see cref="PluginReportOutput.Error"/>.</summary>
    Task<PluginReportOutput> BuildPluginReportAsync(string reportId, Guid? dayId, PluginReportLabels labels, CancellationToken cancellationToken = default);

    /// <summary> Loads the current competition's online-publish settings (slug, displayed title/subtitle,
    /// standings / points flags, enabled). When the competition has no row yet, returns defaults seeded from
    /// its metadata (slug from identifier, title from name, subtitle from the date range). </summary>
    Task<OnlinePublishSettings?> GetOnlinePublishSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveOnlinePublishSettingsAsync(OnlinePublishSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gathers one publish tick's data for the online live-results service: the competition's day list (for the
    /// spectator day switcher) plus the given day's groups and computed result rows — built from the same
    /// computed results the protocols use. Returns <see cref="OnlineResultsSnapshot.Empty"/> when no competition
    /// is selected.
    /// </summary>
    Task<OnlineResultsSnapshot> GetOnlineResultsSnapshotAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary> Loads the current competition's results-monitor settings (the list of output HTML files with
    /// their group selection, columns and timing). Returns <see cref="MonitorSettings.Empty"/> when no row is
    /// stored yet. </summary>
    Task<MonitorSettings?> GetMonitorSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves the current competition's results-monitor settings.</summary>
    Task SaveMonitorSettingsAsync(MonitorSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// The absolute output directory the monitor HTML files are written into — the active session day's folder
    /// (<c>events/&lt;id&gt;/day{N}</c>), so the screens live with the day whose results they show. Monitor
    /// files are addressed by file name only; this resolves where they live so the page can both write and open
    /// them. Returns null when no competition or day is selected.
    /// </summary>
    string? GetMonitorOutputDirectory();

    /// <summary>Resolves a monitor file name to its absolute path under <see cref="GetMonitorOutputDirectory"/>
    /// (the active day's folder). Returns null when no competition/day is selected or the name is blank.</summary>
    string? ResolveMonitorFilePath(string fileName);

    /// <summary>
    /// Builds the renderable monitor documents for the given day — one per active output file — from the day's
    /// computed results: each file's chosen groups (in day order), filtered to its selected columns and
    /// already-formatted. Pairs each document with its target file path so the caller can write it. Returns an
    /// empty list when no competition/day is selected or no file is configured.
    /// </summary>
    Task<IReadOnlyList<MonitorFileDocument>> BuildMonitorDocumentsAsync(
        Guid dayId, MonitorLabels labels, CancellationToken cancellationToken = default);

    /// <summary>
    /// Builds the renderable monitor document for a <b>single, possibly-unsaved</b> file — its chosen groups
    /// (in day order) filtered to the shared <paramref name="columns"/> selection, formatted from the day's
    /// computed results. Used by the configuration page's live preview, so reordering / hiding a column or
    /// toggling a group re-renders without saving first.
    /// </summary>
    Task<MonitorDocument?> BuildMonitorPreviewAsync(
        Guid dayId, MonitorFile file, ResultColumnSelection columns, MonitorLabels labels,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads (off the UI thread, once) the day's computed result snapshot the monitor preview builds from, so
    /// the page can cache it and re-render the preview on a column/group toggle <b>without</b> a DB round-trip
    /// (see <see cref="BuildMonitorPreview"/>).
    /// </summary>
    Task<MonitorPreviewSource?> GetMonitorPreviewSourceAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>Synchronously builds one monitor document from a file + the shared <paramref name="columns"/>
    /// selection + a cached <see cref="MonitorPreviewSource"/> (no I/O), for instant live-preview re-renders as
    /// the user edits the shared columns or a file's groups.</summary>
    MonitorDocument BuildMonitorPreview(
        MonitorFile file, ResultColumnSelection columns, MonitorPreviewSource source, MonitorLabels labels);

    /// <summary>Loads the current competition's chip-price overrides (note → price/day), ordered by note.</summary>
    Task<IReadOnlyList<ChipPriceOverride>> GetChipPriceOverridesAsync(CancellationToken cancellationToken = default);

    /// <summary>Appends a new, blank chip-price override to the current competition and returns it.</summary>
    Task<ChipPriceOverride> AddChipPriceOverrideRowAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves an edited chip-price override (note, price).</summary>
    Task UpdateChipPriceOverrideAsync(ChipPriceOverride priceOverride, CancellationToken cancellationToken = default);

    Task DeleteChipPriceOverrideAsync(Guid overrideId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a participant's "pays the raised (late) fee" flag (competition-level, independent of any
    /// day). Affects the participant's computed total entry fee.
    /// </summary>
    Task SetParticipantPaysRaisedFeeAsync(Guid participantId, bool paysRaisedFee, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets «Мандатку пройдено» (<see cref="Entities.Participant.CheckedIn"/>, competition-level) on every listed
    /// participant in one write. Returns how many rows were changed. Has its own writer so the debounced
    /// row save never wipes it.
    /// </summary>
    Task<int> SetParticipantsCheckedInAsync(IReadOnlyList<Guid> participantIds, bool checkedIn, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks (or unmarks) that a participant gets a particular entry-fee discount. Idempotent. The
    /// FSOU-member discount is auto-applied from <see cref="Participant.IsFsouMember"/> and must not be
    /// toggled through here.
    /// </summary>
    Task SetParticipantDiscountAsync(Guid participantId, Guid discountId, bool on, CancellationToken cancellationToken = default);

    /// <summary>Loads the current competition's entry-fee discounts; the FSOU-member discount sorts first, the rest by name.</summary>
    Task<IReadOnlyList<EntryFeeDiscount>> GetEntryFeeDiscountsAsync(CancellationToken cancellationToken = default);

    /// <summary>Appends a new, blank entry-fee discount to the current competition and returns it.</summary>
    Task<EntryFeeDiscount> AddEntryFeeDiscountRowAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves an edited entry-fee discount (name, percent, applies-to-chip-rental).</summary>
    Task UpdateEntryFeeDiscountAsync(EntryFeeDiscount discount, CancellationToken cancellationToken = default);

    Task DeleteEntryFeeDiscountAsync(Guid discountId, CancellationToken cancellationToken = default);

    // ── Additional participant fields (Р-13…Р-19)

    /// <summary>The competition's additional participant fields in display order (plugin fields of disciplines in
    /// use are created first, Р-17). Empty without a competition.</summary>
    Task<IReadOnlyList<CustomField>> GetCustomFieldsAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates a user field; its key is generated from the label (Р-14) and made unique. Null when the
    /// label is blank or no competition is selected.</summary>
    Task<CustomField?> AddCustomFieldAsync(
        string label, CustomFieldKind kind, IReadOnlyList<ChoiceOption> options, CancellationToken cancellationToken = default);

    /// <summary>Saves a field's label, kind, options and order (the key never changes).</summary>
    Task UpdateCustomFieldAsync(CustomField field, CancellationToken cancellationToken = default);

    /// <summary>Deletes a field and all its values (Р-15). False when it is a plugin's field whose discipline is
    /// still used in the competition (nothing deleted).</summary>
    Task<bool> DeleteCustomFieldAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>True when the field belongs to a plugin whose discipline the competition uses (cannot be deleted).</summary>
    Task<bool> IsCustomFieldLockedAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Stores one participant's value of a field (normalised, Р-18/Р-19; blank deletes it). Returns the
    /// stored value.</summary>
    Task<string> SetParticipantFieldAsync(Guid participantId, string key, string? value, CancellationToken cancellationToken = default);

    /// <summary>«Дії → Заповнити стать за групою»: every participant without «Стать» gets the one the group of their
    /// first day gives (Ч… / Ж…; a mixed or unnamed group gives none). One write, undoable. Returns how many were filled.</summary>
    Task<int> FillParticipantSexFromGroupsAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates the participant fields declared by the plugins whose disciplines the competition uses (Р-17).</summary>
    Task EnsurePluginFieldsAsync(CancellationToken cancellationToken = default);

    /// <summary>The additional fields a participant import can fill (Р-59): the competition's fields, then the fields
    /// switched-on plugins declare for import that the competition does not have yet (created by an import that
    /// brings values for them, Р-60), each with the names it goes by in files.</summary>
    Task<IReadOnlyList<ImportField>> GetImportFieldsAsync(CancellationToken cancellationToken = default);

    /// <summary>The additional fields an XML participant file can fill — a field whose name (or plugin import name)
    /// is an element / attribute of the file's records (UOF <c>&lt;Pol&gt;</c>), with how many records carry it. The
    /// import fills the ones listed in <see cref="UofParticipantData.FileFieldKeys"/>.</summary>
    Task<IReadOnlyList<ImportFileField>> GetImportFileFieldsAsync(UofParticipantData data, CancellationToken cancellationToken = default);

    /// <summary>The saved column mapping for a CSV/Excel header set: the competition's own, else the app default.</summary>
    Task<string?> GetImportMappingAsync(string headerSetHash, CancellationToken cancellationToken = default);

    /// <summary>Remembers a confirmed column mapping for the competition and as the application default.</summary>
    Task SaveImportMappingAsync(string headerSetHash, string json, CancellationToken cancellationToken = default);

    // --- Relay teams (Р-20…Р-26), current session day

    /// <summary>True when the current day's default discipline or some group's runs a relay.</summary>
    Task<bool> CurrentDayHasRelayAsync(CancellationToken cancellationToken = default);

    /// <summary>Over every day of the open competition: whether some group runs a relay and whether some number has a
    /// course variant — what the «Змагання → Естафета» menu shows.</summary>
    Task<RelayMenuInfo> GetRelayMenuInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>The «Команди» page: relay groups of the day, their teams with legs and computed results, and the
    /// competition's participants as candidate runners.</summary>
    Task<TeamsData> GetTeamsDataAsync(CancellationToken cancellationToken = default);

    /// <summary>A relay group's settings on the current day; null when the group doesn't run it.</summary>
    Task<RelayGroupSettings?> GetRelayGroupSettingsAsync(Guid groupId, CancellationToken cancellationToken = default);

    Task SaveRelayGroupSettingsAsync(RelayGroupSettings settings, CancellationToken cancellationToken = default);

    /// <summary><paramref name="count"/> teams of a group numbered from <paramref name="firstNumber"/> (taken numbers
    /// skipped) — «Додати команду» makes one. Returns how many were created.</summary>
    Task<int> CreateTeamsAsync(Guid groupId, int count, int firstNumber, CancellationToken cancellationToken = default);

    /// <summary>Saves a team's own fields; false when the number is taken on the day (Р-20) or not positive.</summary>
    Task<bool> UpdateTeamAsync(TeamEdit edit, CancellationToken cancellationToken = default);

    /// <summary>
    /// «Присвоєння номерів» on «Команди»: gives the current day's teams new numbers in one write (null = no number);
    /// a number may pass from one team to another. False — nothing written — when a number is not positive or two
    /// teams of the day would share one (Р-20).
    /// </summary>
    Task<bool> SetTeamNumbersAsync(IReadOnlyList<TeamNumberChange> numbers, CancellationToken cancellationToken = default);

    /// <summary>Deletes a team; its runners stay on the day without a leg.</summary>
    Task DeleteTeamAsync(Guid teamId, CancellationToken cancellationToken = default);

    /// <summary>Takes the participant off their relay team on the current day (team and leg cleared; they stay on the
    /// day in their group). False when they are not on the day or on no team.</summary>
    Task<bool> ReleaseTeamRunnerAsync(Guid participantId, CancellationToken cancellationToken = default);

    /// <summary>Puts a participant on a leg (adding them to the day when needed) or, with null, clears the leg.</summary>
    Task<bool> AssignRelayLegAsync(Guid teamId, int leg, Guid? participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The participant tables' relay cells («Команда №» / «Етап» / «Номер етапу», typed on a runner's row) on the
    /// request's day — any day, not only the session's. A team number the day has no team for creates the team
    /// (in the runner's relay group, else the day's only relay group); no leg = the runner's leg when free, else the
    /// first free one; a leg a teammate holds swaps the two; a leg another runner holds is refused with
    /// <see cref="TeamPlacementStatus.LegTaken"/> until asked again with <see cref="TeamPlacementRequest.ReplaceOccupant"/>.
    /// A runner who does not run the day yet joins it in the team's group (Р-22).
    /// </summary>
    Task<TeamPlacementOutcome> PlaceTeamRunnerAsync(TeamPlacementRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// A runner's «Команда» / «Номер команди» cell in the participant tables (any day). «Команда» works like a rogaine
    /// team: the runner joins the team of that name (their group's first), a new name makes a new team, an empty cell
    /// takes them off the team. «Номер команди» belongs to the team: on a runner already on a team the change is asked
    /// (<see cref="TeamPlacementStatus.ConfirmTeamChange"/> — renumber the team, or move only this runner — and
    /// <see cref="TeamPlacementStatus.NumberTaken"/>), then repeated with the answer in <see cref="TeamCellEdit.Choice"/>.
    /// </summary>
    Task<TeamPlacementOutcome> EditRunnerTeamAsync(TeamCellEdit change, CancellationToken cancellationToken = default);

    /// <summary>
    /// Another group for a runner on a relay team (any day), as the page's question was answered: only this runner — off
    /// the team, into the group, still on the day (<see cref="TeamPlacementStatus.Released"/>) — or the whole team into
    /// another relay group of the day, its runners following (<see cref="TeamPlacementStatus.TeamChanged"/>, Р-22).
    /// Unchanged for a runner on no team, the team's own group, a group not on the day, or a team move into a group that
    /// runs no relay.
    /// </summary>
    Task<TeamPlacementOutcome> ChangeTeamRunnerGroupAsync(TeamGroupEdit change, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every runner's relay place on the day as stored (team, leg, filled legs), keyed by participant id; a runner on no
    /// team is absent. A cheap read (no results), so the participant tables repaint every row a relay edit moved — the
    /// swapped teammate, the replaced holder, a renamed team's runners — at once, before the full reload.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, TeamPlacement>> GetTeamPlacementsAsync(Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The courses each team of the day was given by number in its own group (<see cref="RelayNumberCourse"/>, in leg
    /// order), keyed by team id; a team without any (or without a number) is absent. Moving such a team to another group
    /// is asked first: those courses stop applying there.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<RelayNumberCourse>>> GetRelayNumberCoursesAsync(
        Guid dayId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the courses of leg numbers on the current day (<see cref="RelayCourseMode.ByBib"/>, Р-41) — typed on the
    /// «Команди» page (a file's assignments come with the course import, <see cref="ImportGroupsAsync"/>). Returns how
    /// many were stored.
    /// </summary>
    Task<int> SetLegCoursesAsync(IReadOnlyList<LegCourseEntry> entries, CancellationToken cancellationToken = default);

    /// <summary>
    /// The raw rows of a day plus its computed results and passages, from one snapshot — what the assistant's analytics
    /// tables are built from (<c>AnalyticsDatasetBuilder</c>). Null when no competition / no such day.
    /// </summary>
    Task<Models.Mcp.AnalyticsDayData?> GetAnalyticsDayDataAsync(Guid dayId, CancellationToken cancellationToken = default);
}

/// <summary>Outcome of a participant import, for reporting back to the user.</summary>
/// <param name="Added">How many participants were newly created.</param>
/// <param name="Updated">How many existing participants were matched by FOU code and updated.</param>
/// <param name="DaysCreated">How many days were created to satisfy referenced ProgEvent numbers.</param>
/// <param name="RelayTeamsCreated">Relay teams the import created (a UOF file's teams come without numbers).</param>
/// <param name="RelayUnplaced">Relay runners put on a team without a leg — more runners than the team's legs.</param>
/// <param name="RelayWithoutTeam">Relay-day runners the file gives no team (or no relay group) — entered on the day
/// without one.</param>
/// <param name="EmptyTeamRegions">Regions left without anybody whose name is another region's plus a team number
/// («м.Київ8» beside «м.Київ»): what an earlier import made of a region team; the user deletes them on «Регіони».</param>
public readonly record struct ParticipantImportResult(
    int Added, int Updated, int DaysCreated, int RelayTeamsCreated = 0, int RelayUnplaced = 0, int RelayWithoutTeam = 0,
    IReadOnlyList<string>? EmptyTeamRegions = null)
{
    /// <summary>The import touched relay teams — the result is worth reporting.</summary>
    public bool HasRelay => RelayTeamsCreated > 0 || RelayUnplaced > 0 || RelayWithoutTeam > 0;
}

/// <summary>A relay group on a day that the import must make a relay one (its discipline override set to the relay):
/// the file marks the day as the runners' relay («3Е») and neither the day nor the group runs a relay yet.</summary>
public sealed record RelayGroupDay(int DayNumber, string GroupName);

/// <summary>Outcome of a bulk rental-chip range add, for reporting back to the user.</summary>
/// <param name="Added">How many chips were newly added.</param>
/// <param name="Skipped">How many requested numbers already existed and were skipped.</param>
public readonly record struct RentalChipBulkResult(int Added, int Skipped);

/// <summary>Outcome of <see cref="ICompetitionEditorService.MarkStatementPrintedAsync"/>: the flag field's key and
/// whether it had to be created.</summary>
public readonly record struct StatementPrintedMark(string Key, bool FieldCreated);

/// <summary>Outcome of a rental-chip file import, for reporting back to the user.</summary>
/// <param name="Added">How many chips were newly added.</param>
/// <param name="Skipped">How many distinct numbers in the file already existed and were skipped.</param>
public readonly record struct RentalChipImportResult(int Added, int Skipped);

/// <summary>Outcome of a finish read-out import, for reporting back to the user.</summary>
/// <param name="Added">How many read-out rows were newly logged.</param>
/// <param name="Skipped">How many records were already logged (identical content) and were skipped.</param>
/// <param name="AddedIds">Ids of the newly-logged rows, in log order — used to auto-print just the new reads.</param>
/// <param name="Duplicates">The skipped records, each pointing at the already-logged row it repeats. A caller
/// watching a file that is re-read whole every tick must decide for itself which of these are genuinely new
/// re-reads (see <see cref="FinishReadoutDuplicate"/>).</param>
/// <param name="AddedReads">The newly-logged records as (row, key, mark) — the same shape as
/// <paramref name="Duplicates"/>, so a file-watching caller can mark them seen: on the next tick they come
/// back as duplicates and must not be mistaken for a repeat read.</param>
public readonly record struct FinishReadoutImportResult(
    int Added,
    int Skipped,
    IReadOnlyList<Guid> AddedIds,
    IReadOnlyList<FinishReadoutDuplicate> Duplicates,
    IReadOnlyList<FinishReadoutDuplicate> AddedReads)
{
    public FinishReadoutImportResult(int Added, int Skipped) : this(Added, Skipped, [], [], []) { }
}

/// <summary>A read-out record that was already logged, so nothing was written for it.</summary>
/// <param name="ReadoutId">The existing log row this record is identical to.</param>
/// <param name="ContentKey">The record's content signature — stable across re-reads of the same physical
/// row, so a caller can tell a row it has already seen in the file from one that just appeared.</param>
/// <param name="ReadMark">The moment the chip was read out, raw from the file ("Read on" / "read at"), or
/// empty when the format carries none. A runner who reads out a second time produces the same
/// <paramref name="ContentKey"/> — same start, finish and punches — but a NEW mark, so the pair
/// (key, mark) identifies one physical read-out.</param>
public readonly record struct FinishReadoutDuplicate(Guid ReadoutId, string ContentKey, string ReadMark);

/// <summary>Outcome of a group import, for reporting back to the user.</summary>
/// <param name="Added">How many groups were newly attached to the day.</param>
/// <param name="Updated">How many existing groups on the day were updated (update mode only).</param>
/// <param name="ScatterFallbackGroups">
/// Names of groups that, on a Scatter («розсіювання») day, imported a course with only a single valid
/// running order and so were forced to «Заданий напрямок» (SetCourse) instead of inheriting the day's
/// Scatter default. Empty when the day is not Scatter or every group had genuine variants.
/// </param>
public readonly record struct GroupImportResult(
    int Added, int Updated, IReadOnlyList<string> ScatterFallbackGroups)
{
    public GroupImportResult(int Added, int Updated) : this(Added, Updated, []) { }

    /// <summary>Groups whose course the file gives with a choice («one of these controls», a run in any order — IOF 3.0)
    /// and that were therefore imported as a «mixed» pattern («Змішаний»).</summary>
    public IReadOnlyList<string> MixedGroups { get; init; } = [];
}

/// <summary>Outcome of a control-point import, for reporting back to the user.</summary>
/// <param name="Imported">How many control points ended up in the day after the import.</param>
/// <param name="Added">How many points were newly added (in add-only mode).</param>
/// <param name="Replaced">True when the whole set was replaced.</param>
public readonly record struct ControlPointImportResult(int Imported, int Added, bool Replaced);
