---
paths:
  - "**/Undo/**"
  - "**/*Undo*"
  - "**/*EditHistory*"
---

# Undo / redo — internals

(The «Schema changes» rules stay in CLAUDE.md «Undo / redo».)

Data-level undo (user page `website/content/start/undo.md`). A step is
a `Guid` flowing with the async call (`BusinessLogic/Services/Undo/UndoScope` — AsyncLocal step + owner, leased: a task
that outlives its `Enter` no longer writes into the step); the station sends it as `X-OrientPyx-Undo-Step` and the
host's `RpcDispatcher` enters it with the station's **token** as owner.
- **Journal** (`DataAccess/Persistence/Undo/`): `UndoRecorder` (SaveChanges / transaction / command interceptors added
  in `EventDbContextFactory.Create`) records every changed row (type, key, old/new values) into the in-memory
  `UndoJournal.Shared` of the process that owns `event.db`, on commit only; a bulk statement (`ExecuteUpdate/Delete`,
  raw DML) under a step makes it `NotUndoable`. `UndoStoreGuard` (inside the router, over the local `EventStore`) runs
  reads under `UndoScope.Suppress()` (a read that seeds — the FSOU discount — never joins a step) and `Touch`es the step
  for writes (empty ≠ unknown). Limits: 200 steps per (competition, owner), 200 000 changes, 20 000 per step.
  `ReleaseAsync` forgets a competition's steps.
- **Action log** («Довідка → Журнал дій», `ActionLogViewModel`): the same
  recorder captures EVERY committed `SaveChanges` (step or not) and appends it to `<competition>/action-log.jsonl`
  (`Persistence/ActionLog/ActionLogFile`, one `ActionLogEntry` per line, values as invariant text cut at 300 chars — a
  JSON value (a settings row) kept whole up to 64 000 — ≤500 rows per write) with the origin
  (`DataChangeOrigin.Current ?? SelfOrigin`); a modified row also keeps its identifying columns (`Context`: `*Id`, names,
  numbers, plus `UndoRecorder.IdentifyingColumns` — a start protocol's / draw page's `Kind`, a plugin row's
  `DisciplineId`, a chip price's `Note`). Bulk DML → one «Bulk» line with its SQL verb; migrations are kept out
  (`SetMigrating`). Read through `IEventFiles.ReadActionLogAsync` (a station asks the host);
  `CompetitionEditorService.GetActionLogAsync` resolves ids to names (points rules included), names the row
  (`Subject`), hides service columns (`HiddenFields` / `HiddenEntityFields`, «Порядок» → «Позиція в списку: змінено»)
  and turns a JSON value into the values that changed inside it (`ActionLogJsonDiff`: a path of properties / items by
  name, day or code, lists as sets; a settings row whose changes sit under one named item gets it as `Subject`). The page
  names everything: `ActionLog.Field.*` / `ActionLog.Json.*` labels, and code values (enums, disciplines, result column
  keys) through the editing page's own texts (`ActionLogViewModel.CodeText`); statuses stay codes. A new enum column or
  settings property → a `CodeText` line / an `ActionLog.Json.<Prop>` key. Never journal the log itself into event.db.
- **Revert**: `IEventStore.RevertUndoStepAsync` (`UndoReverter`): net effect per row → checked against the DB (third
  value / gone = conflict; value already back = skipped, `AlreadyReverted` when everything is) → the state AFTER the
  revert checked for `UndoUniqueRules` (bib, chip per day, names — `TextKey`), `UndoReferenceRules` (every Guid
  relation by convention) and closed days (`DayLocked`, step stays) → the saves replayed backwards
  in batches (one `SaveChanges` per original save made the revert of a range clear take seconds): a save that adds /
  removes a row of a table with a unique index, or changes a column such an index covers, is replayed on its own
  (unique indexes see the original intermediate states), and a row added / removed in a batch ends it before it is met
  again (`Core/Undo/UndoRevertBatchTests` counts the revert's change sets). All or nothing, one transaction, journalled under the
  revert's own step (redo = revert of the revert). `IEditHistoryService` wraps it and recomputes the points-rule copy
  (`CompetitionInfo.PointsRulesJson` is never journalled — `UndoRecorder.ExcludedColumns`).
- **UI** (`Presentation/Services/Undo/`): `IUndoHistory` — undo/redo stacks per (page `UndoKey`, page `UndoDayId`),
  100 each, cleared on another competition / role / `INetworkClient.HostRestarted`; `UndoGesture` decides the step
  synchronously at the moment a value changes: an open `Begin(label)` gesture (paste / fill-down in `SheetTable`, page
  multi-row actions), else the live cell's edit session (`LazyEditCell` opens it with «column — row»), else a new step;
  `UndoGesture.Programmatic()` for program-made row changes (no step, redo kept). A page opts in with `UseUndo`,
  captures with `CaptureUndo(label)` and runs each write through `RunUndoAsync(step, …)` (`PageViewModelBase`);
  debounced pages override `FlushPendingWritesAsync` and flush before switching the day. Undo waits for those writes,
  reverts under the busy overlay and awaits the page's `ReloadAsync` (whole-row DTO saves would otherwise write a stale
  row back). Keys in `MainWindow.TryUndoKey` (not in a `TextBox`), the «Файл → Правка» submenu and the cell-menu items
  (`SheetTable.UndoMenu`) all go through `EditMenuViewModel`. Not undoable (§10 of the plan): imports, draws, mass
  start, copy between days, delete-all / delete day, the finish page, forms outside tables, app.db pages, system writes.
  Entries hold only a Guid and a label — never a row VM. Tests: `Core/Undo/*`, `Ui/Undo*`.
