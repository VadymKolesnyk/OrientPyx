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
`StartProtocolSettings.Default(kind)`. Start columns are their own enum (`StartProtocolColumn`: Start/№/ПІБ/
рік/клуб/регіон/ДЮСШ/тренер/кваліф./чіп/група). Source data: `GetStartProtocolDataAsync(dayId)` reads
`ParticipantDay.StartTime`/`Chip`.)

(**Online live results** — «Онлайн-результати» (in the «Протоколи» top menu) publishes the active session day's
already-computed results to a Supabase project that a separate, already-deployed React spectator frontend reads
(repo `VadymKolesnyk/o-results`: `web/` + `online-db/schema.sql`; self-hosting how-to for users —
`website/content/race-day/online-site.md`).
OrientPyx only does the publisher side: a background process (`OnlineResultsViewModel`, surfaced in the top-bar
activity block via `OnlineResultsActivity`) builds a snapshot each tick with `ICompetitionEditorService.
GetOnlineResultsSnapshotAsync(dayId)` — which reuses `GetResultProtocolDataAsync`, so it's the same computed data
the protocols show — and upserts it via `IResultPublisher`/`SupabaseResultPublisher` (DataAccess, PostgREST). The
**connection keys** (Supabase URL, secret service-role key, public frontend URL, interval) are app-level: columns on
`AppSettingsRow`, edited on the Settings page (`IAppSettingsService.Get/SaveOnlineApiSettingsAsync`,
`OnlineApiSettings`). The **per-competition publish options** (slug, title, subtitle, standings/points flags) live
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

(**IOF XML export** — «Результати → Експорт IOF XML» / «Старт → Стартовий протокол (IOF XML)», one singleton
`IofExportViewModel` (`Kind` set by the open command; plan and decisions: `docs/iof-xml-export-plan.md`). Data:
`ICompetitionEditorService.GetIofExportDataAsync(dayIds, kind)` (`CompetitionEditorService.IofExport.cs`) — one
snapshot per day, the protocol rows from `ReadResultProtocolDataAsync` / `ReadStartProtocolData` (shared with the Word
protocols), the splits from `BuildDaySplitViews` (shared with the HTML splits), the groups' strategy answers as
`IofClassInfo`, the runners' extras as `IofRunnerData`; several days of results also carry the summary data + settings
(null settings → the page fills the app default, as «Підсумковий протокол» does). `IofExportBuilder` (BusinessLogic,
helpers in `Services/Iof/`) builds the values-only IOF 3.0 tree (`Models/IofXmlDocument.cs`): a person per runner, a
patrol per rogaine team (Leg 1, team result in `OverallResult`), a team per relay team (member per leg, team place on
the last leg), several days = `Event/Race` + `@raceNumber` (= the day number) and the running «по сумі днів» total in
individual groups (`ISummaryProtocolBuilder.RankGroups` per day N over the counted days ≤ N). A day still open ⇒
`status="Snapshot"` and unread runners `Inactive`; closed ⇒ `Complete` / `DidNotStart`. A runner's course name is the
course file's (`GroupCourseVariant.SourceCourseName/Family`, kept by the course import), else «група_код». `IofXmlWriter`
(DataAccess/Documents) writes it in `IOF.xsd` order, UTF-8 without BOM, "\n". The page options persist per competition
(`IofExportSettingsRow`, `Get/SaveIofExportJsonAsync`). Tests validate every output against the committed official
schema `tests/OrientPyx.Tests/Iof/IOF.xsd` (`Checks.IsIofXml`) and compare `Golden/iof-*.xml`.)
