---
paths:
  - "**/*Relay*"
  - "**/*Scatter*"
  - "**/*Mixed*"
  - "**/*CourseVariant*"
  - "**/*LegCourse*"
  - "**/*TeamCourse*"
  - "**/*NumberVariants*"
  - "**/*SplitGroups*"
  - "**/Iof*"
  - "**/Uof*"
  - "**/*Matcher*"
---

# Course formats (Mixed, Scatter, relay courses) and relay

Notable formats: **Mixed** (змішаний) judges against a course *pattern* (`<seq>` ordered runs,
`[N …]` any-of blocks, nesting) like a set course. **Scatter** (розсіювання) has several valid
orders (variants) per (day, group) stored in the `GroupCourseVariant` event-DB table (renamed from
`ScatterVariant`); each runner's variant is auto-detected from their read-out (best-matching order,
`Toolkit.VariantMatcher`) and then judged like a set course against it. A variant may also be a mixed
pattern (matched through `CourseMatcher`, never expanded into orders). **Relay** (естафета) legs run the
group's course, or — per `GroupDaySettings.CourseAssignmentMode` (Р-41) — a named course from the same
`GroupCourseVariant` rows: `ByBib` (`LegCourseAssignment` per leg number, typed on «Команди» or brought by the course
import — there is no separate leg-course file import), `TeamSet` (a course set per team — its own, else its
leg numbers' `LegCourseAssignment` codes, else the group's — distributed over the read legs by
`Toolkit.TeamCourseAssignment`, least missed controls, Р-42), `PerLeg` («своя на кожен етап»: leg N of every team
runs a variant whose `GroupCourseVariant.Leg` = N — the «Етап» column the same «Групи» courses table shows only in this
mode; several on one leg = the read-out's best match (`VariantMatcher.Best`), unread = «не визначено»; none = «дистанцію
не призначено»; `Leg` is saved in every mode so switching modes loses nothing; a course re-imported under the same code
keeps its leg; outputs show `RelayLegResult.ShownCourseCode` (except the monitor and online results — the variant is not shown there), null only for a code equal to the leg number — migration
`GroupCourseVariantLeg` moved the former «code = leg number» rows into `Leg`). The former `ByLeg` mode is gone (migration
`DropRelayByLeg` turns it into `ByBib` rows). `LegCourseAssignment.GroupId` (nullable) tells the row's group; the
calculator ignores a row naming another group.

**OCAD variations by number.** `IofXmlParser` keeps every variation in `IofCourse.AllVariants` (nothing merged — a
relay's «1AAAAA» and «4AAAAA» run the same controls) besides the distinct `Variants`, and reads the file's number/leg
assignments into `IofCourse.TeamCombinations` (2.0.3 `<TeamCombination>` by `CourseVariationId`, 3.0
`TeamCourseAssignment` / `PersonCourseAssignment` by course name). «Розділення груп» (`SplitGroupsViewModel`) asks per
course with variations «Розсіювання» / «Естафета» + «варіант за номером етапу» / «набір на команду»
(`IofCourse.VariationUse`, default relay for a multi-leg OCAD relay, a relay day or an existing relay group) or
«своя на кожен етап» (`RelayPerLeg`, the default when the file allows variations on legs — `IofCourse.HasLegs`);
`ImportGroupsAsync` then makes a relay group (`LegCount` from the file, all variations, the assignments via
`IEventStore.ReplaceGroupLegCourseAssignmentsAsync`) or a scatter one (all variations when numbered, else the distinct
orders). «Змагання → Естафета → Варіанти за номерами» (beside «Команди»; `NumberVariantsViewModel`,
`GetNumberVariantsAsync` → `NumberVariantsData`) lists number → variation for map handout: `Rows` (every stored
assignment, with its own group and the group of the team/runner holding the number — `GroupMismatch` = the calculator
never applies it, both cells red; F8 «Перенести в групу команди» rewrites the row's group) and, in a second table,
`Unassigned` (legs of numbered teams in `ByBib`, or `TeamSet` without a set of their own; numbered runners of a
non-relay group that has rows). The variation cell is a combo of the group's variants in both tables, saved at once via
`SetLegCoursesAsync` (`LegCourseEntry.GroupId` = the row's group; blank removes the row); after each save the page re-reads (`RequestReload` — own writes skip the bus) and merges the rows in place, so a given number moves up.
The upper table exports like «Кількість карт».

**IOF 3.0 course details** (`IofXmlParser`): a file of several races reads the `RaceCourseData` whose `raceNumber` is the
day number (`Parse(xml, raceNumber)`; none ⇒ `RaceUnresolved`, `XmlImportFlow` asks for the race); `CrossingPoint` /
`EndOfMarkedRoute` controls are neither control points nor part of an order; a `CourseControl` with several `Control`s
(«one of») or a run of `randomOrder="true"` becomes `IofCourse.Pattern` (`[1: 31 32]`, `[3: 41 42 43]`) and
`ImportGroupsAsync` makes such a single course a «Змішаний» group (`GroupImportResult.MixedGroups`, reported); lengths
are xsd:double, rounded. Every variant keeps the file's course name / family (`GroupCourseVariant.SourceCourseName` /
`SourceCourseFamily`, carried by code across a hand edit) — the IOF export names the runner's course by it.
**The way back** — «Групи → Експорт дистанцій (IOF XML)» (`IofExportBuilder.CourseData.cs`) writes the day as 3.0
`CourseData` the parser reads into the same groups: a plain group = a course of its name; variants (scatter, a relay not in
`Group` mode) = courses named by `SourceCourseName` else «група_код» in the family «група», `PersonCourseAssignment` /
`TeamCourseAssignment` from `LegCourseAssignment`, «своя на кожен етап» as `ClassCourseAssignment` + `AllowedOnLeg`; a
mixed pattern `[1: …]` = one `CourseControl` with several `Control`s, `[N: …]` of all = `randomOrder="true"`, anything else a
run in random order (logged). Round trip: `Core/IofMeosParityTests`.
**Classes of a course** (`IofXmlParser`, MeOS reads the same): 3.0 `ClassCourseAssignment` (`CourseName`, else every
course of the `CourseFamily` — or of a family the `CourseName` names) → `IofCourse.Classes`; classes running the same
courses on the same legs are one `IofCourse` (named by the shared family, else the only course, else the first class);
`AllowedOnLeg` → `IofCourseVariant.Leg` (a course on several legs = one variant per leg). 2.0.3 `Course/ClassShortName`
→ `Classes`. «Розділення груп» offers the classes as the groups («Групи з файлу: …»); without it (the assistant)
`IofCourseData.ByFileClasses()` makes one course per class. `ImportGroupsAsync` stores `v.Leg` (else the code's
former leg) and `LegCount` = max(combination legs, highest `Leg`). `CourseControl/Score` → `IofControl.Score` →
`ControlPoint.Points`; a replace-all import keeps a code's former points when the file has none.
ClassList `Leg` elements (else `maxNumberOfTeamMembers` > 1) → `IofClassEntry.LegCount` → an EMPTY `LegCount` of a
group that is relay on the day (`ImportClassListAsync`).

## Relay (естафета)

Built-in discipline `DisciplineId.Relay` (`RelayStrategy`, `CompetitorModel.TeamWithLegs`).
`Team` (day + group, number unique per day; the table was `RelayTeams` until migration `TeamEntity`) holds the team; a runner is placed on a leg via `ParticipantDay.TeamId` + `Leg`; the leg number «100.2»
is computed (`Toolkit.RelayBib`), never written to `Participant.Number`. Group settings: `LegCount`,
`MassStartTime`, restarts (`RestartTimesJson`, `RestartRanking`), `CourseAssignmentMode`. The calculator's relay
pass (`DayResultsCalculator.Relay.cs`) judges legs in sequence (leg N starts at leg N−1's finish or the restart),
sums adjusted leg times, ranks teams and copies place/points to every member; `TeamDayResult` /
`RelayLegResult` carry the team and leg results, `ParticipantDayResult.Team/Leg/LegBib` link a runner to them.
Pages/outputs: «Команди» (teams + legs), day-grid team/leg columns, read-out log, result/start protocols
(`ResultProtocolGroup.RelayTeams`, sub-rows), import (CSV `relay.*` targets, IOF `EntryList` `TeamEntry` — the schema
has no team number there, so such teams come without one unless the source writes an off-schema `BibNumber`;
`StartList` / `ResultList` `TeamStart|TeamResult/BibNumber`), draw
(a team is the unit, leg 1 gets the minute), monitor (`MonitorRowKind.Team/Leg`), HTML splits (leg start + leg
course), summary («за очками» counts relay points; «за часом» skips relay days, Р-39), online (`relay_teams`).
- **A team may have no number** (`Team.Number` is `int?`): a UOF import makes its teams without numbers, the user
  types them later (in step with OCAD). Show/sort it through `Models/TeamNumbers` (`Text`/`Bib`/`SortKey`/`Label`
  — blank number, blank «100.2», sorted last); such a team is skipped online (`relay_teams.num` is the key) and gets
  no «за номером етапу» course; plugins see `TeamCompetitor.Number` = 0.
- **A runner may be on a team without a leg** (`TeamId` set, `Leg` null — «без етапу»): an import with more
  runners than legs leaves the extras so; evaluated alone, never placed; listed in `TeamRow.Unplaced` and in red
  on «Команди»; `IEventStore.ReleaseTeamRunnerAsync` takes a runner off the team. (In a rogaine group `Leg` null is
  the normal state — see «Rogaine teams» below.)
- **UOF relay** (`UofXmlParser`): «3Е» in `ProgEvent` = the runner's relay day (`UofParticipant.RelayDayNumbers`),
  `GrupRel` = the relay group there (`GroupOn(day)`), `Prim` = team name, `PsRel` = leg (`<RelayLeg>` is the number of
  a region's team in the team standings → «№ команди», and the region loses that suffix: «м.Київ8» → «м.Київ» №8). The import matches a number-less team by its exact name in the group, sets a missing `LegCount`
  from the file, marks the relay group-days (`RelayGroupDay`) or makes a new all-relay day a relay day, never skips a
  runner, and reports teams created / without a leg / without a team (`ParticipantImportResult`, `RelayImportReport`).
  A **relay event of its own** (baz4051 «2-х етапні естафети»: no «Е» day and no `GrupRel` anywhere) is read otherwise:
  `Group` = relay group, `Prim` = team, `RelayLeg` = leg (`PsRel` 0; a file filling `PsRel` keeps it); such rows are
  `UofParticipant.RelayOnImportedDays` ([JsonIgnore]) and `ResolveImportedRelayDaysAsync` (editor, before the store)
  gives them the import's days — the target day, else the file's days, else the competition's relay days, else every day.
  A `RelayLeg` equal to the region's suffix never makes a file such an event (`UofXmlParser.RelayEventLegElement`).
- **Composition** (veteran / mixed relays): `Group.MinAgeSum` («Мін. сума віку», from «Ж135») and the group name's sex
  give `TeamRow.Composition` (`RelayComposition`: age sum over the runners on legs, «немає жінки», «чоловік у жіночій
  команді») — the «Склад» column on «Команди» and two readiness warnings; the team's result never changes.
  After any participant import, `RelayDaySwitchOffer` asks per day with new teams whose own type is not a relay
  (`GetRelayDaySwitchesAsync`) to make it one (`SwitchDayToRelayAsync`: groups keep what they run — the former type
  becomes their own override, a built-in relay override is cleared).

## Rogaine teams (the same `Team`, no legs)

A rogaine team (`CompetitorModel.Team`) is a `Team` of the day and group like a relay one, its members on
`ParticipantDay.TeamId` with `Leg` null; there is no competition-level team name any more (`Participant.Team` was
dropped by migration `TeamEntity`: each rogaine day's names became teams per (day, group, `TextKey`), the names of
runners in no rogaine group went to the additional field `team-text` «Команда (текст)»). `RogaineStrategy.Rank` is
unchanged — it groups by `TeamMemberEntry.TeamId` (`(GroupId, TeamId)`) instead of the name; a runner on no team is
out of competition. Every consumer keys a rogaine team by `TeamId` (protocol `ResultProtocolRow.TeamId`, winners,
IOF patrols (an EntryList / StartList team with everyone on leg 1 + `LegOrder` is read back as a rogaine team), MOP, team standings, readiness `MixedScoringTeam`) and names it by the team's name.
- **Legless everywhere**: `TeamPlacement.HasLegs` / `RelayGroupSettings.HasLegs` / `TeamRow.HasLegs` (= `LegCount > 0`)
  — no «Етап» column, no «Номер етапу», never «неповна», no draw by team (members are drawn alone), no relay-day switch
  offer. `PlaceTeamRunnerAsync` with `Leg` null joins a legless team (`JoinTeamAsync`); a leg is `LegOutOfRange`.
- **«Команди»** (`GetTeamsDataAsync`) lists rogaine groups with `LegCount` 0 and their teams with `Members` (no legs, no
  result row, «П/К» / «Статус (суддя)» disabled through `SheetColumnBuilder` `enabledPath`); one page,
  opened for one kind (`RelayTeamsViewModel.ShowKind`): «Змагання → Рогейн → Команди» (menu while
  `RelayMenuInfo.HasRogaineGroups`) or «Змагання → Естафета → Команди»; numbers stay unique over both kinds (`_dayTeams`),
  the undo history is per kind. «Присвоєння номерів» numbers the shown ones.
- **Import**: `UofParticipant.Team` (CSV «Команда», `ImportTarget.Team`) is written only on the group-days whose
  discipline is `CompetitorModel.Team` — the editor passes them (`TeamGroupDaysAsync`) to
  `IEventStore.ImportParticipantsBatchAsync(teamGroupDays)`, which finds the team by `TextKey` in the group or makes one
  without a number.
- **Copy between days** (`CopyParticipantsBetweenDaysAsync`): a copied runner of a rogaine team joins the team of the
  same name in their group on the target day (made when missing) when that group is rogaine there too; relay teams are
  not copied.
