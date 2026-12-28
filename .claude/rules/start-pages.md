---
paths:
  - "**/*MassStart*"
  - "**/*MapCount*"
  - "**/*Draw*"
---

## Mass start («Масовий старт»)

«Старт → Жеребкування → Масовий старт» (`MassStartDrawViewModel` / `MassStartDrawView`, a tab beside the two draws): one start per group,
no minutes drawn. A row per group of the day (checkbox, «Поточний старт», editable «Старт»); with a relay on the day
also «Етапів» and one «Перезапуск етапу N» column per leg 2…(longest relay) — `Restarts[i]` cells, disabled where the
group has no such leg. Nothing is written until «Призначити старт» → `ICompetitionEditorService.ApplyMassStartAsync`
(`CompetitionEditorService.MassStart.cs`, existing store writers only — no RPC change): every runner's
`ParticipantDay.StartTime`; in a relay the leg-1 runners (and runners on no leg) get it, and the group's
`MassStartTime` + `RestartTimesJson` are replaced (blank = no restart; legs beyond `LegCount` dropped). The typed
values are page memory per day (`DrawSettingsKind.MassStart`, `DrawGroupRowSettings.Restarts`); a group with nothing
remembered seeds from the competition (relay settings, else the runners' common start). Tests: `Core/MassStartTests`.
This page is the only editor of a relay's mass start and restarts: the «Групи» relay strip edits legs, restart ranking
and leg courses only, and its save re-reads the group's relay settings first so it never writes back stale ones.

## One «Жеребкування» with three tabs

«Старт → Жеребкування» (`OpenStartDrawCommand`) opens the tab used last on this computer (`IUiPreferencesService.StartDrawWay`:
`Lanes` | `Classic` | `MassStart`); there is no menu item for the mass start. The tab strip on top of the three pages is
`DrawMethodSwitchView` over the shared `DrawMethodSwitchViewModel` — a `TabControl` with empty tabs, a click opens the tab's page.
A readiness problem or the assistant asking for the draw never lands on the mass start tab (`OpenMinuteDrawAsync`). The pages
(`DrawViewModel`, `ClassicDrawViewModel`, `MassStartDrawViewModel`) and their per-day settings stay separate. When runners of the day are already read out,
`DrawRunQuestion` asks first: «Лише без старту» (`BusinessLogic/Services/DrawRerun`: only units with no start, after the last start of
their lane / group) or «Жеребкувати всіх». Tests: `Core/SecretaryFlowTests`, `Ui/ClassicDrawUiTests`.

## «Аналіз старту»

«Учасники → Дії → Аналіз старту» and the button on top of the three «Жеребкування» pages, both through `IStartOrderFlow` (`StartOrderViewModel` / `StartOrderView`): the manual re-ordering of a group's start plus a highlight
of competitors who start one right after the other from the same region / club / ДЮСШ. The comparison is
`BusinessLogic/Services/StartNeighbours.MatchesPrevious` (names via `TextKey`; a blank value, no start or the same start time never
match); the view model runs it over the order ON SCREEN — every group when the field changes, the moved group in `MoveTo` — and marks
the rows (`MatchesPrevious` also tints the gap, so a run is one block) and the groups (`MatchCount` = pairs). The field is
`IUiPreferencesService.StartAnalysisField` (per computer, `None` at first). Tests: `Core/StartNeighboursTests`, `Ui/StartOrderUiTests`.

## Seeding and handicap («Посів», «Гандикап»)

The classic draw page has a «Спосіб» combo per group row (`DrawGroupRowSettings.Method`: `Draw` | `Seeded` | `Pursuit`; an old row
reads as `Draw`); a team / rogaine / relay group (`DrawGroup.IsIndividual` false) stays on the draw (disabled, tooltip on the name).
The shared strip is `Controls/DrawSeedingPanel` over `DrawSeedingViewModel` (days checkboxes, «За: часом / очками», seeding source /
field / «Сіяти N», handicap max lag / restart / «1 очко = N с» / rest mode); the lanes page «Жеребкування» has the same panel behind
a page-level «Посів» checkbox (`DrawSettings.SeedingEnabled`). All state is in the page's `DrawSettings` JSON (`Seeding`, `Pursuit`; no
migration). Inputs: `ICompetitionEditorService.GetDrawStandingsAsync(dayId, earlierDayIds, fieldKey)` (not routed; results of the earlier
days via `ReadJudgedSnapshotAsync` + `ComputeDayResultsAsync`; a day counts only in the SAME group). Pure code in BusinessLogic:
`DrawRatings` (ratings and totals), `SeedOrder.Arrange` (unseeded by `StartDrawService.DrawGroupOrder` first, seeded after, best last;
equal ratings random), `PursuitDraw` (`MakePlan` / `Assign` / `FirstFree`). Pursuit start = group start + lag with the fraction of
a second CUT OFF (approved); the exact lag is `ParticipantDay.HandicapGap`, written by `SetParticipantDayStartTimesBatchAsync`
(`DrawStartAssignment.HandicapGap`; every draw / mass start clears it, `KeepGap` = manual start-order edit leaves it) and shown by the
start-protocol column `HandicapGap`. Without seeding / handicap the draw is bitwise the old one for a fixed seed. Tests:
`Core/SeedingTests`, `Core/PursuitTests`, `Ui/ClassicDrawUiTests`.

## Map counts («Кількість карт»)

«Старт → Кількість карт» (`MapCountsViewModel` / `MapCountsView`): one read-only `SheetTable` over the whole
competition — a row per group, a column per day with the group's headcount on that day (`null` = the group is
not on the day, shown blank), a trailing «(без групи)» row (amber) for day members with no group, per-day totals in
the table's status bar (`SheetColumnBuilder.Summary(path)` opts a column in), and an optional reserve (percent,
rounded up, but at least N maps) that adds a «День N + запас» twin per day. Data: `ICompetitionEditorService.
GetMapCountsAsync` → `MapCountsData` (BusinessLogic/Models/MapCounts.cs), joined to existing participants like the
dashboard. Export reuses the participants' CSV/Excel flow (`IParticipantExportFlow.RunAsync(view, day, nameKey)`)
over `SheetTable.ExportView()`. The reserve is page state only (not persisted).
