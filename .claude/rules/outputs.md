---
paths:
  - "**/*Protocol*"
  - "**/*Monitor*"
  - "**/*Online*"
  - "**/*Publisher*"
  - "**/*Docx*"
  - "**/*IofExport*"
  - "**/*IofXmlWriter*"
  - "**/Services/Iof/*"
  - "docs/online-snapshot.md"
---

# Result outputs: monitor, Word protocols, online results, IOF XML

(**Every Word document's preview is paged, in the .docx's own measures** — `Views/Pages/PreviewSheet` scales the
writers' page margins (720 twips), footer distance, fonts (11 pt protocols, 10 pt summary), cell margins and column-width
rules by 720 / 595.3 px per pt, and sets Word's single line (1.15 × the size, measured in Word 16 for Times New Roman), so
a preview page holds the rows a Word page holds; the Views bind the sheet padding and the header's font sizes there, the
header TextBoxes are Times New Roman (`TextBox.protocol-inline`), the sheet Border has `UseLayoutRounding="False"`
(whole-pixel header lines added ~2 pt a page) and is the A4 page plus its 1-px border (`LandscapeToPageSize`). The
.docx's empty paragraph after a table is a row of its own (with the table's ½-pt bottom rule when gridded), so a page
may end before it as in Word. Checked against Word by measuring a generated .docx through COM (2026-12-17): the same
page breaks, positions within ~1 pt. `Views/Pages/PreviewPager` measures the built
grid's rows once (layout rounding off — whole-pixel rows lost ~3 rows a page) and inserts page breaks — the rest of the
page, the bottom margin with the footer, a grey gap, the next top margin — so the sheets show A4 pages as Word breaks
them (rows marked keep-with-next stay with the next one: captions, header rows, a team block). A header of another
height only moves the breaks (`Repaged`), never rebuilds the table: a rebuild of a few hundred rows costs about a
second. A cell is one TextBlock, the row's rules one `PreviewRowLines`; header edits never rebuild (the header is
the VM's properties). The officials' block is a row of that grid (`PreviewOfficialsBlock` mirrors the .docx table);
the sheet Border has only a `MinHeight`, no clip. Previews cap at 200 rows with an in-sheet note
(`Protocols.Preview.Truncated`). In the .docx the officials are a borderless table set 1 cm in — role | name, one line a row
(`DataAccess/Documents/DocxProtocolParts`, used by both writers).)

(Plugin and additional-field columns in these outputs: `.claude/rules/plugins.md`, «Extra result columns».)

(**Results monitor** — «Результати на монітор» (`MonitorResultsViewModel`): the generation loop ticks every second,
builds the day's documents only when a file is due (its «Оновлення», default 5 s) and writes a file only when its
content changed: the page `rezNN.html` and beside it `rezNN.data.js` (`MonitorFile.DataFileName`,
`IMonitorHtmlWriter.WriteData` — one `orientPyxMonitor({...})` call, ASCII JSON). The open page (file://, so no
`fetch`) loads that script every 2 s and swaps its header / groups in place when their stamps changed, keeping the
group at the top of the screen at the same offset; a data file with another layout (timing, `PageVersion`) or none
at all ⇒ the old reload at the top of a scroll cycle. Browser-checked in `Core/MonitorLiveDataTests`
(`[BrowserFact]`: headless Edge/Chrome, skipped without one).)

(The result protocol — «Протоколи результатів» — now exports a per-group results protocol to a
Word .docx via `IResultProtocolBuilder` (BusinessLogic) + `DocxResultProtocolWriter` (DataAccess,
Open XML SDK). The template — orientation, ordered/visible columns, header text — is stored **per
competition day** in `event.db` (`ResultProtocolSettingsRow`, JSON keyed on `EventDayId`, accessed via
`ICompetitionEditorService.Get/SaveResultProtocolSettingsAsync(dayId)`); a day with no row is seeded from
the app-level default (`AppSettingsRow.ResultProtocolJson` via `IAppSettingsService`). The page shows a
**live document preview** (`ProtocolPreviewViewModel`) — the actual mock-up built from the same builder the
export uses, filled with real participants of the selected day — whose column headers are drag-reorderable
(code-built `Grid` via the shared `ProtocolPreviewTable` + `IProtocolPreviewHost`). The «Протоколи» top menu hosts it.

The «Старт» menu also hosts two **start protocols** built on the same pattern (per-day template + live
preview + .docx export, reusing `ResultProtocolDocument` + `DocxResultProtocolWriter`): «Стартовий протокол»
(regular — one section per group, members ordered by start time within the group) and «Стартовий суддівський
протокол» (judges — one section per start minute, members of that minute across all groups; undrawn runners
in a trailing "no start time" section). Both run off one `StartProtocolsViewModel` (singleton, `Kind` set by
the open command) → `IStartProtocolBuilder`/`StartProtocolBuilder` (BusinessLogic, produces a
`ResultProtocolDocument`). Template stored per day **and per kind** in `event.db`
(`StartProtocolSettingsRow`, JSON keyed on `(EventDayId, Kind)`) via
`ICompetitionEditorService.Get/SaveStartProtocolSettingsAsync(dayId, kind)`; a missing row seeds from
`StartProtocolSettings.Default(kind)`. **Judges' time** (`UseJudgeTime` / `JudgeTimeZero`, `Services/JudgeTime`) shifts the printed
starts only — the builder works on a shifted copy of the data and prints the line under the header; a start before 00:00:00
keeps the sheet in the calendar time and the page / the assistant refuse to export. The app-level default never keeps the zero.
Start columns are their own enum (`StartProtocolColumn`: Start/№/ПІБ/
рік/клуб/регіон/ДЮСШ/тренер/кваліф./чіп/група). Source data: `GetStartProtocolDataAsync(dayId)` reads
`ParticipantDay.StartTime`/`Chip`.)

(**Online live results** — «Онлайн-результати» (in the «Протоколи» top menu) publishes the active session day's
already-computed results to a Supabase project that a separate, already-deployed React spectator frontend reads
(repo `VadymKolesnyk/o-results`: `web/` + `online-db/schema.sql`; self-hosting how-to for users —
`website/content/race-day/online-site.md`).
OrientPyx only does the publisher side: a background process (`OnlineResultsViewModel` over an `OutputRunner` — loop,
pause, the top-bar `OutputActivity`, failure logging, stop on another competition; `.claude/rules/live-outputs.md`)
builds a snapshot each tick with `ICompetitionEditorService.
GetOnlineResultsSnapshotAsync(dayId)` — which reuses `GetResultProtocolDataAsync`, so it's the same computed data
the protocols show — and upserts it via `IResultPublisher`/`SupabaseResultPublisher` (DataAccess, PostgREST). The
**connection keys** (Supabase URL, secret service-role key, public frontend URL, interval) are app-level: columns on
`AppSettingsRow`, edited in the «Підключення» block at the top of the page's «Сайт OrientPyx» tab — folded to one line
once complete, locked while publishing (`IAppSettingsService.Get/SaveOnlineApiSettingsAsync`, `OnlineApiSettings`; the
Settings page no longer has them). The page is a `TabControl` of four tabs — «Сайт OrientPyx», «MOP (MeOS Protocol)» (`MopViewModel`),
«API для табло» (`MeosApiViewModel`), «Автоекспорт» (`AutoExportViewModel`); the last three are in `live-outputs.md`. The **per-competition publish options** (slug, title, subtitle, standings/points flags) live
per competition in `event.db` (`OnlinePublishSettingsRow`, JSON) via
`ICompetitionEditorService.Get/SaveOnlinePublishSettingsAsync` (`OnlinePublishSettings`), seeded from the
competition metadata. The service-role key never leaves the local app DB. Start numbers are optional: a runner
without one (or the second holder of a shared one) goes under a stable negative `bib` (`OnlineResultRow.UnnumberedKey`,
from the participant id — the same on every day; the site shows only a positive bib), and the publisher deletes that
stand-in row once the runner gets a number (`PruneUnnumberedAsync`). Relay groups publish to a separate
`relay_teams` table, never to `results`; a project without it just logs a warning — contract in
`docs/online-snapshot.md`. The site computes «Сума» itself; its tie-break is the page's «Пріоритетний день у «Сумі»»
(`OnlinePublishSettings.PriorityDayId` / `NoPriorityDay`, the summary protocol's rule) sent as
`display_config.priorityDay` / `noPriorityDay` — none = the site's old rule. A failing tick is written to the activity
log once per problem, plus the recovery and each run's first published tick. The **team standings** with «Публікувати
онлайн» (ticked on the standing's page or, the same setting, on this page — `OnlineTeamStandingOption`) ride along with any day (`GetOnlineTeamStandingsAsync` → `OnlineResultsSnapshot.TeamStandings`, recomputed only
after a bus change of the run's competition): the publisher upserts `team_standings` (key `event,standing_id,team_key`)
only when the set changed, deletes gone standings / teams after the upsert and lists them in
`display_config.teamStandings`; a project without the table → `IResultPublisher.StandingsUnsupported` (logged once, the
list left out of `display_config`). The site shows them as «Командний залік» (`#/<slug>/team[/<standing>]`); the page's «Посилання для глядачів» adds `#/<slug>/team` while any is published.)

(**IOF XML export** — «Результати → Результати й спліти (IOF XML)» / «Старт → Стартовий протокол (IOF XML)», one singleton
`IofExportViewModel` in three modes (the third: the entries, below) (`Kind` set by the open command; title / text / nav / help keys follow it — the
start mode's header «?» is a block help `Help.IofStartList`). Data:
`ICompetitionEditorService.GetIofExportDataAsync(dayIds, kind)` (`CompetitionEditorService.IofExport.cs`; the whole recipe — saved options, data, summary default, builder,
writer — is `IIofExportService`, which the page and the assistant call: `live-outputs.md`) — one
snapshot per day, the protocol rows from `ReadResultProtocolDataAsync` / `ReadStartProtocolData` (shared with the Word
protocols), the splits from `BuildDaySplitViews` (shared with the HTML splits), the groups' strategy answers as
`IofClassInfo`, the runners' extras as `IofRunnerData`; several days of results also carry the summary data + settings
(null settings → the page fills the app default, as «Підсумковий протокол» does). `IofExportBuilder` (BusinessLogic,
helpers in `Services/Iof/`) builds the values-only IOF 3.0 tree (`Models/IofXmlDocument.cs`): a person per runner, a
patrol per rogaine team (Leg 1, team result in `OverallResult`), a team per relay team (member per leg, team place on
the last leg), several days = `Event/Race` + `@raceNumber` (= the day number) and the running «по сумі днів» total in
individual groups (`ISummaryProtocolBuilder.RankGroups` per day N over the counted days ≤ N). A day still open ⇒
`status="Snapshot"` and unread runners `Inactive`; closed ⇒ `Complete` / `DidNotStart`. A runner's course name is the
course file's (`GroupCourseVariant.SourceCourseName/Family`, kept by the course import), else «група_код». A relay
member carries `TimeBehind`/`Position type="Leg"` (OK legs of teams in competition, ties share) and `type="Course"` when
the legs run named courses (`IofRaceResult.LegRanks`), and its `OverallResult` is the team after that leg
(`StandingsAfterLegs`: status through the leg — the first failed leg, a missing earlier runner = DNS, NotCompeting for a
team «поза конкурсом» —, running total, place / gap among the teams in competition OK through it; the last run leg =
the team's own result) — MeOS writes the same, and LiveResults shows a relay runner only by it; `RelayLegsAsPersons` (results only, saved in the settings)
writes a class «група — етап N» per leg instead of the teams (RouteGadget). Every `Organisation` has a stable numeric `Id` (`Services/Iof/IofOrganisationIds`: FNV-1a of type + `TextKey` of the
name, 8 digits — MeOS imports a runner's club only with an id; never change the formula) and `ShortName` = the name (the
only club field LiveResults reads). The day's courses go out as `CourseData`
from «Групи → Експорт дистанцій (IOF XML)» (`IIofExportService.BuildCourseDataAsync` → `GetIofCourseExportDataAsync` →
`IofExportBuilder.CourseData.cs`, the mirror of what `IofXmlParser` reads back; variants get one `ClassCourseAssignment`
per course with its name — RouteGadget's course import stops on a family alone). `IofXmlWriter`
(DataAccess/Documents) writes it in `IOF.xsd` order, UTF-8 without BOM, "\n". **EntryList** («Учасники → Експорт → Заявки (IOF XML)», the page's third mode): `IofExportBuilder.Entries.cs` over
`IofDayExport.Entries`; days of a person with one class + chip = one `PersonEntry`, others are entries of their own (a fee
paid per day too), which the import joins (`ImportPersonMatch.RepeatedRows`: same code, else name + birth date, disjoint days;
an import into one day skips the person's other-day rows, `OtherDayRows`); a patrol = `TeamEntry` with everyone on
`Leg` 1 + `LegOrder` (`IofEntryListReader.IsPatrol`). **`ua:` extensions** (`Models/IofExtensions`, `IofExportBuilder.Extensions.cs`,
namespace `…/iof/ua/1` = the page `website/content/iof/ua/1.md` + `1.xsd` — change all together, a changed meaning = version 2):
only what IOF has no element for, blank never written, only with `IofExportOptions.Extensions` (off = the file is byte for
byte the plain one). One saved tick, on by default (`IofExportSettings.Extensions`), for every IOF file: the page's three modes, the
auto-export, the scoreboard API, the assistant (a `null` in `IofExportRequest` = the saved setting); under it a tick per element / additional field / plugin column —
`IofExportSettings.HiddenFields` keeps the UNTICKED ids (`IofExtensions.PersonChoices` / `ResultChoices` / `FieldChoice` /
`ColumnChoice`), so a new field is written; a new `ua:` element → a choice + `IofExport.Field.<id>`. Tests: `Core/IofUaExtensionsTests`. The page options persist per competition
(`IofExportSettingsRow`, `Get/SaveIofExportJsonAsync`). Tests validate every output against the committed official
schema `tests/OrientPyx.Tests/Iof/IOF.xsd` (`Checks.IsIofXml`) and compare `Golden/iof-*.xml`. **Consumers**:
`Core/IofConsumerTests` emulates how RouteGadget 2, LiveResults Client and MeOS's import read the files (rules taken
from their source) and writes the files to `tests/TestResults/<run>/consumers`; the real parsers run over them with
`scripts/consumers/rg2-check.mjs` (an rg2 checkout) and `scripts/consumers/lr-check` (LiveResults' parser compiled
from a checkout) — usage and the known limits (one day per file for RouteGadget / LiveResults / MeOS, the relay-leg
classes mapped by hand in RouteGadget) in `tests/README.md`. «Онлайн-результати → Автоекспорт» keeps the same
ResultList / StartList fresh in a folder of this computer: `live-outputs.md`.)
