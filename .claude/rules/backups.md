---
paths:
  - "**/*AutoBackup*"
  - "**/*Backups*"
  - "**/BackupFolder*"
  - "**/IBackupFolder*"
  - "**/BackupFileInfo*"
  - "**/ArchiveContent*"
  - "**/EventArchiveService*"
  - "**/RemoteArchiveService*"
---

# Automatic backups («Файл → Резервні копії»)

Small «data only» `.opyx` copies of the competitions this computer works on, into a folder of this computer; restored with
the normal archive import. Docs `website/content/race-day/backups.md`. Tests: `Core/AutoBackupTests`, `Ui/BackupsUiTests`.

- **Content** — `IEventArchiveService.ExportAsync(id, path, ArchiveContent content = Full)`: `Data` packs the vacuumed
  `event.db` copy (`VACUUM` runs on the temp copy from the SQLite backup API, never the live db), the root `*.json`, and the
  `*.xml / *.csv / *.json` lying **directly** in `day{N}` folders (`EventArchiveService.IsDataFile`). No logs, nested
  folders, pdf / ocd / docx / html, other archives; `app-shared.json` / `plugins.json` are written as always, so it imports like a
  full archive. A station asks its host with `GET /files/archive?content=data` (`Wire.ArchiveContentQuery`); an older host
  ignores it and sends a full archive (accepted). The method was already free of the `eventFolderPath` rule
  (`RpcContractTests.CompetitionFreeMethods`); `NetworkProtocol.Version` is bumped by whoever finishes the release.
- **Settings** per machine, off by default: `Models/AutoBackupSettings` (`Enabled`, `Folder`, interval 1…120, `KeepLast`
  1…500, `OnDayClose`, `OnExit`, `Hourly`), `AppSettingsRow.AutoBackupJson` (app migration `AutoBackup`),
  `IAppStore.Get/SaveAutoBackupJsonAsync`, `IAppSettingsService.Get/SaveAutoBackupSettingsAsync`, always `Normalized()` (the
  switch is on only with a folder). **Choosing a folder never switches it on**; switching off keeps the folder.
- **One backup** = `BusinessLogic/Services/AutoBackup/AutoBackupEngine` over `IBackupFolder` (DataAccess `BackupFolder`: the
  folder's files, the content hash): export to `<folder>\<id>\.new-<guid>.opyx` → `ContentHash` (the entries' names + bytes,
  with the two SQLite header change counters zeroed, so an unchanged competition hashes the same) → the same as the newest copy
  (plain: any kind; marked: only marked ones; manual / before clearing: never) = no file → name `<id> yyyy-MM-dd HH-mm-ss[ [mark]].opyx`
  (`BackupNaming`; marks «день N закрито» / «вихід» / «вручну» / «перед очищенням») → prune (`BackupRetention`: plain copies only — last
  `KeepLast` + with `Hourly` the last of each hour; marked copies are never deleted).
- **The service** `Presentation/Services/AutoBackupService` (singleton; started from `App` after the API, `BackupOnExit(15 s)`
  in `desktop.Exit` and first in `MainWindowViewModel.ShutdownNetworkAsync` — a station is still connected then). It listens
  to `IDataChangeBus` (any origin; the path is the host's folder, on a station the identifier; `IdentifierOf` takes the last
  segment) and marks the competition dirty; the session's competition is dirty at the start and when opened. A loop (pool,
  `UndoScope.Suppress()`) ticks every interval: dirty ones → `Regular` copies; then the **closed days** (`GetDaysAsync`,
  `EventDay.IsLocked`) are compared with the set last seen (first sight = baseline, no copy) and a newly closed day makes a
  `DayClosed` copy; a `Days` change wakes the loop for that look at once (1 s coalesce). One backup at a time (`_gate`).
  Failures: `Classify` → `AutoBackup.Log.Error.<Kind>`, once per kind in the activity log, the competition stays dirty (retried at
  the next tick), success after failures = «recovered». Own `OutputActivity` (not `OutputRunner`: it spans competitions);
  ⏸ pauses, ⏹ = `Enabled = false`, ⚙ opens the page. A role switch clears the state.
- **Before «Очистити базу зчитки…»** `BackupBeforeClearAsync` makes a `BeforeClear` copy whether or not the copies are on (no folder chosen →
  `<data root>/backups`); a failure asks whether to clear without one.
- **Page** `BackupsViewModel` / `BackupsView` (menu «Файл → Резервні копії…» declared once in `MainWindow.axaml`): the
  settings card autosaves 400 ms after a change (`ApplyAsync` saves + reconciles the running service), the folder + the
  explicit `ToggleSwitch` (disabled without a folder), the list of the open competition's copies (`SheetTable`,
  `LayoutKey = "backups.list"`), «Відновити…» → `RestoreRequested` → `MainWindowViewModel.ImportCompetitionFileAsync` (the
  import window with the conflict choice), «Показати у папці» (`FileReveal`), «Зробити копію зараз» (`BackupNowAsync`, `Manual`).
