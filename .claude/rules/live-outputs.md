---
paths:
  - "**/OutputRunner*"
  - "**/OutputActivity*"
  - "**/Services/Mop/**"
  - "**/Models/Mop/**"
  - "**/*MopUploader*"
  - "**/CompetitionEditorService.Mop*"
  - "**/Online/HttpOutput*"
  - "**/LocalPortBinder*"
  - "**/IofExportService*"
  - "**/IIofExportService*"
  - "**/IofExportRequest*"
  - "**/*AutoExport*"
  - "**/MeosApi/**"
  - "**/*MeosApi*"
---

# Live outputs (MeOS parity: auto-export, MOP, API)

Only IOF XML 3.0 and MOP 2.0
are written. Stage 0 (the shared base, no user-visible change), the auto-export (stage 2), MOP (stage 3: core + the «MOP» tab)
and the API (stage 4: server, settings, controller + the «API для табло» tab) are in, each in its section below. Settings rule: shown on the feature's own page, stored at their level — the
competition's / day's values in event.db, this machine's (server URLs, folders, ports, intervals) in app.db
(`IAppStore` is per machine, never routed).

- **`IIofExportService.BuildAsync(IofExportRequest)`** (BusinessLogic, singleton, NOT routed — it runs over the routed
  `ICompetitionEditorService`, so a station builds from the host's data): the one IOF recipe — the saved
  `IofExportSettings` (a request's `Organisation` / `IncludeBirthDates` win; `Groups` null = all), `GetIofExportDataAsync`,
  the app's summary settings when the competition has none (multi-day ResultList), `IIofExportBuilder` + `IIofXmlWriter`.
  Event name = the competition's «Інформація» name (else the session's), « — <DayLabel> N» for one day of several;
  creator «OrientPyx <entry-assembly version>»; `DayLabel` comes localized in the request (BusinessLogic has no strings).
  «Експорт IOF XML» (`IofExportViewModel`, which keeps the save dialog and the day-lock offer) and the assistant's
  `export kind=iof_results|iof_start_list` call it, and so do the auto-export and the API. Stage 1 added
  `RelayLegsAsPersons` (null = saved) and `LegLabel` (the localized «етап», like `DayLabel`) to the request, and
  `BuildCourseDataAsync(dayId, dayLabel)` — the day's `CourseData` (simplified «mixed» patterns go to the activity log).
- **IOF imports of stage 1**: a start per day from a StartList (`UofParticipant.StartTimes` / `StartTimeOn(day)`, protocol
  16); the person-id issuer to match by (`Services/Iof/IofPersonIds`, a person's only id is always «Код ФСОУ»,
  the import window asks only when some person has ids of ≥ 2 issuers);
  `IofListReader` ClassList → groups of the day / OrganisationList → clubs + regions (editor `ImportClassListAsync` /
  `ImportOrganisationsAsync` with `apply: false` for the preview; `Presentation/Services/IofListImport` = preview +
  one undo step).
- **`OutputRunner`** (`Presentation/Services`, one per output, created by its page VM with `OutputRunnerOptions`): tick on
  start, then every interval; `tickOnChange` also ticks `ChangeDelay` (1 s) after an `IDataChangeBus` change of the run's
  competition, any origin (a `SemaphoreSlim(0,1)` folds a burst into one tick; the interval stays as the fallback). Ticks
  run on the pool under `UndoScope.Suppress()`; pause skips them (resume waits for the next interval). A tick calls
  `ReportSuccess()` itself where its output counts as delivered (Supabase: right after the upsert, before its own log lines);
  an exception is a failure: `Classify` → (localization key, detail), a new key = one activity-log line
  «<LogName> failed (<key tail>): <detail>» + the page's `ErrorKey` line, the same key again = `ErrorRepeatKey` («attempt
  N») only, success after failures = «<LogName> recovered after N failed tick(s)» + `RecoveredKey`. It owns the top-bar
  `OutputActivity` (generic title key; Running / Paused / Failing — red while failing and not paused; status line from
  `StatusText(state, failures)`; ⏸ ⏹ ⚙) and stops itself when the session opens another competition (another day does not
  stop it); `Stopped` (UI thread) is where the page does its bookkeeping. Online results run on it
  (`OnlineResultsViewModel`, log name «Online results: publishing»); the results monitor only uses `OutputActivity`.
  Tests: `Ui/OutputRunnerTests`.
- **`MopIds`** (`BusinessLogic/Services/Mop`): the integer ids MOP / the MeOS API need. Entity = FNV-1a over the Guid's
  16 bytes & 0x7FFFFFFF, 0 → 1 (`Of`); a set of one kind goes through `Assign` (every entity claims its hash, then the
  larger Guid of a collision takes +1 until free — same set ⇒ same ids on every machine). Control: numeric 1…99999 = the
  number (canonical «31» before «031»), anything else hashes into [10000, 99999] (`Control`, `AssignControls`); the k-th
  repeat in one course = id + 100000·k (`CourseControls`, MeOS's courseControlId). Never change the formula: a MOP
  server keeps the ids it got. Tests: `Core/MopIdsTests` (fixed values, a real collision).
- **`HttpOutput`** (`DataAccess/Online`): `CreateClient()` (SocketsHttpHandler, pooled connections 2 min, connect 15 s,
  request 30 s), `SendAsync` (transport failure / HttpClient timeout → `PublishException` with `PublishFailureKind`; a
  cancellation asked through the token stays `OperationCanceledException`), `StatusFailure(code, what, body)` (401/403
  Unauthorized, 5xx ServerError, other 4xx BadRequest), `Describe`, `Trim`. `SupabaseResultPublisher` and `MopUploader` use it.
- **`LocalPortBinder`** (`DataAccess/Network`): `StartAsync(build, wantedPort, range)` starts a Kestrel app on the first
  port that binds (Kestrel's `IOException` = taken; 0 = any, one try), `BoundPort`, `FirstFree` (a `TcpListener` probe).
  Used by `NetworkHost` (20 ports from the wanted one), `McpHttpServer` (port picked once and remembered) and
  `MeosApiHttpServer` (20 ports from the wanted one). Tests: `Core/OutputFoundationTests`.

## Auto-export (the «Автоекспорт» tab of «Онлайн-результати», stage 2)

IOF XML into a folder of this computer for LiveResults Client / WinSplits / a site sync. The fourth tab of
«Онлайн-результати» (`OnlineResultsViewModel.AutoExport`, `AutoExportTab`; no menu item of its own), docs `website/content/race-day/auto-export.md`.
- **Settings** (`Models/AutoExportSettings`: folder, prefix, which files, interval 30 s / min 5, on-change, program +
  arguments) are per machine: one JSON column `AppSettingsRow.AutoExportJson` (app migration `AutoExport`),
  `IAppStore.Get/SaveAutoExportJsonAsync`, `IAppSettingsService.Get/SaveAutoExportSettingsAsync` (always `Normalized()`:
  trimmed, file-name-safe prefix, clamped interval). The content options stay the competition's `IofExportSettings`.
  File names are fixed: `<prefix>results.xml` / `<prefix>startlist.xml` (`AutoExportSettings.FileName`).
- **A tick** = `IAutoExportService.ExportAsync(AutoExportRun)` (BusinessLogic `Services/AutoExport`): ResultList of the run's
  day — with «Кілька днів» in the IOF settings, the ticked days (none = all) ∪ the run's day — and StartList of the run's
  day, both from `IIofExportService` (works on the session's competition; the runner stops on another one), written by
  `IAutoExportWriter` (DataAccess `FileSystem/AutoExportWriter`): `<name>.tmp` in the same folder → `File.Move(overwrite)`
  (retried 4× for a reader holding the file) → the write time set to now (a move is no write, and LiveResults Client
  watches its folder for writes to «*.xml» only — `NotifyFilter.LastWrite`, `Changed`; it reads the file and deletes
  it, so the next tick writes it again), the folder created when missing, skipped when the SHA-256 of the content
  without the root's `createTime` equals the file on disk (a stamp time+length+hash avoids re-reading it every tick).
  IO failures become `AutoExportException(AutoExportFailureKind)` (FolderUnavailable / AccessDenied / DiskFull /
  FileInUse / WriteFailed) → the page's `Classify` keys `AutoExport.Log.Error.<Kind>`.
- **The program after a write**: `ProcessStartInfo` with `ArgumentList`, `UseShellExecute = false` — never a shell. The
  arguments text is split like a command line (`AutoExportCommandLine`: spaces, double quotes, `""`), `{file}` replaced
  per argument (case-insensitive) — with `{file}` it runs once per written file, without it once per tick with a write.
  Working directory = the folder; 2-min timeout (then killed with its tree); stdout+stderr tail captured. It never
  throws and never fails the tick; every run is in the activity log («Auto-export: command … exited with N»); a target
  whose last run failed runs again on the next tick even without a write (an upload that did not get through).
- **The tab** `AutoExportViewModel` (singleton `ObservableObject`, like `MopViewModel`; view `AutoExportView`, help
  `Help.OnlineResults.AutoExport`; the page's day picker serves it, the page calls `LoadAsync` / `LoadContentAsync`; ⚙ →
  `OpenRequested` → the page on this tab) on an `OutputRunner` (title `Activity.AutoExport.Title` «Автоекспорт IOF»,
  log name «Auto-export: writing», `tickOnChange` = the on-change tick). App settings are read once (first open) and
  auto-saved 400 ms after a change; the settings card is disabled while running (a run keeps what it started with);
  start validates an absolute folder, a ticked file and a day. The run's day = the session's day at start; a day
  switch does not move it. Log: a write per file, «unchanged» once after each write of that file, every command run.
  «змінити» on the content line → `OpenIofSettingsRequested` → the ResultList IOF page. Any machine may run it.
- Tests: `Core/AutoExportTests` (writer, a folder watcher set up as LiveResults Client's is told about every write,
  command, split, normalisation, a tick over a real competition incl. the retry),
  `Ui/AutoExportUiTests` (start/stop, files, top-bar activity).

## MOP 2.0 core (stage 3: document, diff, transport)

MeOS «Resultat online» (`infoserver.cpp`, `onlineresults.cpp`) to liveresultat (through MeOS's bridge) / OResults. This
is the core only; the settings, the «MOP» tab and the top-bar activity come with 3.4.
- **Data**: `ICompetitionEditorService.GetMopExportDataAsync(dayId, previousDays)` (`CompetitionEditorService.Mop.cs`;
  the editor is not routed, it runs over the routed store, so a station sends the host's data) → `Models/Mop/MopExportData`.
  It is the IOF day read (`ReadIofDayAsync` ResultList: rows, relay teams, resolved starts, splits through
  `IofSplitList.Timed`) plus the Guids of every participant / group / club + region of the competition, so a runner's id
  does not depend on who runs that day. Classes carry per-leg controls: relay `Group` mode = the group's course,
  «своя на кожен етап» = the first variant of the leg, by number / team set = the course of the first number on the leg,
  otherwise the group's. A relay runner gets the leg's start / status / time, and `Input` = the team's `Cumulative` after
  leg N−1 plus the status of legs 1…N−1 (all OK → OK, any failed → the worst, else 0). A relay runner with no team or
  leg, and a rogaine member with no team, is out of competition; so is a result a discipline leaves unranked
  (`UnrankedReason` of the runner or of the relay team — MOP has only 15 for «no place»). A class's `Order` (MOP
  `ord`) is its position in the day's order, 1, 2, … (a receiver sorts by it; equal values would leave it to the id). «Попередні дні» (`previousDays`) = the sum of the OK
  `RankingTime`s of the earlier days the summary protocol counts (no settings → all earlier days), with the worst status
  (a day without a result = DNS). Only individual groups get it; points mode is ignored.
- **`MopBuilder.Build(data, MopOptions)`** (pure) → `MopDocument`:
  - Times are tenths, cut.
  - Statuses: `StatusOf` maps OK (15 out of competition) / MP / DNF / DSQ / OVT / DNS. No status = DNS on a locked day
    without a read-out, else 0. rt > 0 with 0 → 1 + `prel`; 15 without a time → 0. `tstat` combines input and own as MeOS does.
  - «Без групи» and a group not on the day are dropped.
  - Splits only with `SplitsAfterReadout` and a read-out. A repeated control = id + 100000·k, named «31-1» / «31-2».
  - `org` = club or region by `MopOptions.Organisation`, with the other one as fallback; only the used ones are written.
  - The competition name gets « — <DayLabel> N» on a multi-day event (`DayLabel` comes localized). `zerotime` = the
    earliest start floored to the hour. `homepage` is empty and there is no `nat`.
  - Rogaine / score formats go as time + status only: MOP has no points.
- **`MopXml`** (pure, BusinessLogic) writes MeOS's bytes:
  - `<?xml …?>` + two blank lines, then one element per line with no indentation;
  - `encodeXML` escaping (`&#10;`, `&#13;`; other control characters → space);
  - delete = `<cmp id="N" delete="true">\n</cmp>\n`;
  - order competition, ctrl, cls, org, tm, cmp, each by id.

  The golden files pin this; change it only on purpose.
- **`MopDiffer`** keeps the accepted string per `MopKey(kind, id)`.
  - `Prepare` → `MopPackage`. It is complete on the first send, after `Reset()`, when an accepted class / control is
    gone, or when an accepted competitor with `<radio>` now has none (a read-out taken off): MOP cannot clear splits —
    MeOS's server keeps the old `<radio>` when a `cmp` comes without one. Otherwise it holds the deletes (org, tm, cmp) and then the new or changed elements, always whole.
  - `Commit` only after every part was OK; until then the next `Prepare` gives the same changes again.
  - `Documents(64)` cuts the package into parts of 64 elements. Only the first part of a complete send is
    `MOPComplete`; the rest are `MOPDiff`, as in MeOS.
- **`IMopUploader` / `DataAccess/Online/MopUploader`** POSTs through `HttpOutput.SendAsync`.
  - Headers: `competition` (`MopUploadRequest.CompetitionHeader` = MeOS `sanitizeId`), and `pwd` when set.
  - Body: the bytes MeOS posts — every line ended by CR LF (`OnTheWire`; MeOS writes the document to a text-mode file
    on Windows and posts the file; the API answers stay LF as MeOS's), UTF-8 without BOM, `text/plain`;
    `application/zip` (one entry `mop.xml`) when `Compress` and over 1 KB on the wire, or with `ForceZip`.
  - `User-Agent: OrientPyx/<entry version> (MeOS MOP 2.0)` (MeOS sends «MeOS»; no agent is what web firewalls block).
  - The answer body is read whatever the HTTP code. `MOPStatus` OK / BADCMP / BADPWD / NOZIP / ERROR (anything else =
    `Unknown`) → `MopUploadAnswer`. No `MOPStatus` with a non-2xx code → `HttpOutput.StatusFailure`
    (`PublishException`); with a 2xx code → `NotMop`. DTDs are prohibited.
  - A constructor takes an `HttpClient` for tests.
- **`MopPublisher`** (BusinessLogic, transient: one per run, it holds the differ).
  `PublishAsync(MopTarget, dayId, MopOptions)` returns `MopPublishResult(Sent, Complete, Elements, Posts, ZipRejected)`.
  - Another day → a complete send.
  - A non-OK status throws `MopServerException(Status)`; BADCMP also resets, so the next tick sends everything.
  - Every part of one send goes as the first went (MeOS's forceZIP / forceNoZip): after a zipped first part the
    later ones carry `ForceZip`, after a plain one `Compress = false`.
  - NOZIP turns compression off for the run and posts the same part again uncompressed (MeOS stops instead).
  - `SendAllAgain()` is «Надіслати все знову».

  Its tick runs on `OutputRunner` (the «MOP» tab below), which classifies `MopServerException` / `PublishException`.
- **Servers**:
  - OResults: `https://api.oresults.eu/meos`. The password is the OResults event's API key, and the event's start in
    OResults must equal the competition start.
  - liveresultat, through MeOS's bridge `https://www.melin.nu/online/emma/emmaupdate.php`. Create the competition on
    liveresultat.orientering.se/adm, then register the same id + a password on melin.nu's MeOS online page.
  - event-o.tech and any other MeOS «Resultat online» receiver: «Свій сервер» with the site's URL, id and password
    (its endpoint and id format are not public; not tried against the real server yet). Its live page reads `st` as
    the clock time («цокає наживо»), «Відст.» from `rt`, «Сума» from `<input>`, «Спліти» from `<radio>` + the
    class `radio`.
- **Tests**:
  - `Core/MopDocumentTests`: golden `Golden/mop-complete.xml`, `mop-relay.xml`, `mop-2days.xml`, `mop-diff.xml` built
    from fixed Guids; the rules, the differ and the parts.
  - `Core/MopOutputTests`: the editor's data over a real competition, the uploader on a fake handler, the publisher on a
    fake server.
  - `Core/MopConformanceTests` over `Support/MopReferenceServer` — MeOS's reference PHP server (`update.php` /
    `zipupdate.php` + `functions.php`) in C# on a local Kestrel port: PHP's `(int)` competition header, `pwd`, a body
    starting with «P» = zip (NOZIP on `update.php`), MOPComplete clears all but the competition row, a `cmp` replaces
    its splits / total only when it has `<radio>` / `<input>`, a delete keeps the splits. It refuses anything MeOS
    never writes (unknown element / attribute, MeOS's order, malformed numbers and lists, status codes, a time with
    status 0, 15 without a time, an empty bib, `tstat` better than `stat`, a delete in a MOPComplete) and checks the
    links after each send. Its views compute what a MOP site shows (MOP PDF / `show.php`: by (stat, rt), place OK
    only, equal tenths = equal place, gap to the first; totals by `tstat`, `it + rt`). The race-day test (≈ 350
    runners, 2 days, a 3-leg relay, every status, names with `& < > " '`, a tab, an emoji) sends after each change
    (read-outs, corrections, rename, move, delete, club, start, read-out taken off, control off, day closed, day 2 with
    previous days) and compares every class with the result protocol (stat, rt, st, org, bib, splits present, places,
    gaps, relay teams and members) and the totals with the summary protocol by time; the API's `difference` chain fed
    to a second receiver must leave the same tables. Bytes on the wire (CR LF, declaration, User-Agent, ≤ 64
    elements, one content type per send), NOZIP / BADCMP / BADPWD, zerotime vs `st`, a plugin's unranked team.
- **Deliberate differences from MeOS** (everything else is MeOS's, checked by the tests above): `zerotime` is the
  earliest start floored to the hour (MeOS: the user's zero time; `st` is absolute either way, so a site's clock
  does not move); `card` on every competitor; no `competing` (no radio controls), `crs`, `nat`, `maps`, `climb`;
  splits for every course control after the read-out; other control characters become a space (MeOS writes them raw —
  invalid XML); the server's certificate is checked (MeOS ignores an invalid one); 30 s request timeout (MeOS 10 min);
  NOZIP retried uncompressed. Places on a site are by tenths: two runners our protocol separates by hundredths share it
  there; rogaine / score formats go by time (MOP has no points — as MeOS).

## The «MOP (MeOS Protocol)» tab (stage 3.4: settings, run, UI)

Second tab of «Онлайн-результати» (the page is a `TabControl`: «Сайт OrientPyx» / «MOP (MeOS Protocol)» / «API для табло» /
«Автоекспорт», `OnlineResultsViewModel.SelectedTabIndex`, `SiteTab`/`MopTab`/`ApiTab`/`AutoExportTab`). Docs `website/content/race-day/mop.md`.
- **Settings, split by level.** This computer (app.db): `Models/Mop/MopConnectionSettings` — `Server` (Custom — the default and first in
  the list, event-o.tech and other receivers give their own address — / OResults / LiveResultat → `Url` = the preset or `CustomUrl`), `Compress`, `SplitsAfterReadout`, `PreviousDays`, interval
  15 s (5…3600), `OnChange`; one JSON column `AppSettingsRow.MopJson` (app migration `Mop`), `IAppStore.Get/SaveMopJsonAsync`,
  `IAppSettingsService.Get/SaveMopConnectionSettingsAsync` (normalized; corrupt → defaults). The competition (event.db):
  `MopCompetitionSettings` — `CompetitionId`, `Password`, `Organisation` (null = the IOF export's) in `MopSettingsRow`
  (Id 1 + Json, event migration `MopSettings`), `IEventStore.Get/SaveMopJsonAsync` (routed; the write is
  `DataArea.Settings`; protocol 17), `ICompetitionEditorService.Get/SaveMopCompetitionSettingsAsync`. The password is in
  the archive (help + docs say so) and hidden in the action log (`ActionLogJsonDiff.HiddenProperties`).
- **`Presentation/ViewModels/Pages/MopViewModel`** (singleton, an `ObservableObject` — not a page: its «?» go through the
  page's `ShowBlockHelpCommand`, `Help.OnlineResults.Mop` / `MopCompetition`). App settings read once, competition
  settings on every page load (a save never lands in another competition: the folder is remembered); both auto-saved
  400 ms after an edit; fields locked while running. Start validates the URL, the id and the day, then runs a
  `MopRun` (one `MopPublisher` — it holds the differ — target, day, options) on an `OutputRunner` (title
  `Activity.Mop.Title` «Онлайн MOP», log name «MOP: sending», `tickOnChange` = «і одразу після кожної зміни»; ⚙ →
  `OpenRequested` → the page on this tab). «Надіслати все заново» = `SendAllAgain()` + `OutputRunner.Wake()`. NOZIP
  unticks «Стискати» on the page. Status line `Mop.Status.*` («Надіслано: N учасників, M команд; остання відповідь OK
  о …», counts from `MopPublishResult.Competitors/Teams`). `FailureOf` (public static): BADPWD / BADCMP / ERROR / other
  MOP answers → `Mop.Log.Error.BadPassword|BadCompetition|ServerError|NotMop`, `PublishException` →
  `Mop.Log.Error.<Kind>`, else `Unknown`. Any machine may run it; the help says one machine only.
- Tests: `Core/MopSettingsTests` (both round trips, presets, normalisation, `FailureOf`), `Ui/OnlineResultsTabsUiTests`
  (four tabs; MOP start against a local Kestrel MOP server — headers, status, the top-bar activity — and stop).

## API for scoreboards («API для табло», stage 4: server, settings, controller, tab)

MeOS's information server (`restserver.cpp`) for scoreboards, speaker screens and programs written for MeOS. Docs
`website/content/race-day/scoreboard-api.md`.
- **Layers.** `IMeosApiServer` (BusinessLogic interface; per machine, never routed) is
  `DataAccess/MeosApi/MeosApiHttpServer`: its own Kestrel app (`WebApplication.CreateEmptyBuilder`, like `McpHttpServer`
  — not the network host's server, where every path needs a station token). Port: the wanted one, else the next free of 20
  (`LocalPortBinder`); LAN = `ListenAnyIP`, else `ListenLocalhost`. The answers come from
  `BusinessLogic/Services/MeosApi/MeosApiResponder` (singleton, no HTTP types: query + `MeosApiTexts` →
  `MeosApiResponse(status, content type, UTF-8 body)`).
- **HTTP.**
  - Paths `/meos` and `/` as in MeOS; another path → 404. GET only (else 405 + `Allow: GET`).
  - A password (blank = none): the `pwd` query parameter or a `pwd` header; wrong or missing → 401.
  - Every answer has `Access-Control-Allow-Origin: *` (MeOS sends it too) and `Cache-Control: no-cache`.
  - Content types: XML `text/xml; charset=utf-8`, the index `text/html`, refusals `text/plain`.
  - Refusals start with MeOS's own «Error (MeOS): …», so its clients recognise them. Unknown command / request /
    difference → 200 (as MeOS); an unknown `event` / `day` → 404; no competition open → 503.
  - An exception in the responder → 500 and one activity-log line per message a minute.
  - `RequestServed` per request: client IP, the query without `pwd`, status, ms.
- **Routes** (MeOS `getData` / `difference`):
  - No parameter besides `pwd` / `event` / `day`: an index page with links (captions `MeosApi.Index.*`).
  - `get=iofresult|iofstart[&class=id,id]`: `IIofExportService`, the day's ResultList / StartList with the saved IOF
    options. The class ids are MOP class ids, turned into group names (`IofExportRequest.Groups`). MeOS glues its file
    into one line; we send the file as written.
  - `get=competition|class|organization|control|competitor[&class]|team[&class]`: that part of the day's MOP document in
    `<MOPComplete xmlns>`. The document is `GetMopExportDataAsync` + `MopBuilder` with the IOF settings' organisation,
    splits after a read-out and no previous days — the same ids as the MOP output. Controls are MeOS's
    `<control id>name</control>` (a repeat «31-1»). An empty list is an empty `MOPComplete` (MeOS sends no body).
  - `get=status`: `<status version eventNameId onDatabase eventId/>` — the app version, the identifier, 1 on a network
    host, a stable hash of the identifier.
  - `difference=zero` starts a chain: `MOPComplete nextdifference="N"`. `difference=N` → a `MOPDiff` of what changed
    since (a `MopDiffer` per chain, committed when answered) with a new id; nothing changed = an empty `MOPDiff` with the
    same N; the previous id again = its cached answer. 10 chains are kept (most recently used). Another competition or
    day in one chain resets it (a `MOPComplete` again). An unknown id → MeOS's «Unknown difference state…».
  - `get=result` (stage 4b, `MeosResultList`): MeOS's `<results type [leg] to="Finish">` in `MOPComplete`, written as
    MeOS's xmlbuffer does. The class ids are MOP ids. The first asked class (smallest id), else the first class, decides:
    a relay class gives teams (`type=classteam`, `leg="Last"` or N), anything else persons (`classindividual`).
    - Person: `cls` [`team` `leg`] `stat` [`score` = «Бали»] `st` [`rt`] [`place`], then `<name id>` and `<org id>`. `st`
      is always written (the zero time without a start).
    - Team: `cls stat` [`st` after the zero time] [`rt`] [`place`], its name and org, and the person of the asked leg
      (default the last) with no place. A team (or a person) still out with no time is left out; `allrunners` lists
      such persons with `stat="0"`. As in MeOS, the team values are its final result whatever `leg`.
    - Places are the protocol's, never re-ranked: a group place, a relay runner's leg place (`IofExportBuilder.LegRanks`,
      carried in `MopRunnerData.Place`).
    - Sort as MeOS: class order, class id, MeOS's status order, place, name (`LegIndividual`: leg after the class).
      One deviation: an OK result without a place goes after the placed ones.
    - `limit` per class keeps a tie on the last place. `preliminary=false` writes a preliminary result as `stat="0"`.
    - Refused in MeOS's words (HTTP 200, «Error (MeOS): Error: …»): `limit` ≤ 0 «Invalid limit», an unknown `type`
      «Unknown type», `leg` outside 1…33 «Invalid leg».
    - Refused as «Not supported by OrientPyx: …»: `to` / `from` (no radio controls), `module` (MeOS result modules),
      `total=true`, `type=GlobalIndividual|CourseIndividual|GlobalTeam` (we rank within a group only).
    - Times are tenths as in MOP. MeOS 4's restserver multiplies its tenths by 10 again; we follow its documentation
      and MeOS 3.x.
  - `lookup=competitor` (`MeosCompetitorLookup`): `<Competitors>` of the runners found, in MeOS's order:
    - `card`: every runner with that chip;
    - `name` [+ `club`]: `TextKey` match, only when it is unique;
    - `id`: the MOP competitor id;
    - `bib`: the first with that number. MeOS's own lookup by bib finds only runners without a card — not copied.

    Each runner: Name, ExternalId (FSOU code), Club, Class, Card, Status (code + MeOS's English print name, «–» for
    unknown), Start. After a finish also Finish, RunningTime, Place, TimeAfter (to the best OK time of the class, of the
    leg in a relay; «–» for the best). A relay runner adds Team and Leg. With a read-out: Splits. Every course control
    (`MopRunnerData.Course`; a missed one has no Time) gets `<Analysis lost behind mistake leg total>` against the
    runners of the same class, leg and course: «lost» / «behind» = the gap to the best leg / accumulated time (the
    accumulated one only while no control before was missed), leg / total = the places. `mistake` is left blank:
    MeOS's mistake estimate is not done.
    - Times go through `ShownTime` (`MeosXml.Span`).
    - `lookup=dbcompetitor|dbclub` are refused (no runner database); another `lookup` → «Unknown command».
    - The answer is not cached itself (a speaker asks many cards); it is built from the cached day.
  - The index lists `get=result` and a `lookup=competitor&card=<first chip>` link, then `MeosApi.Index.Unsupported`
    (what is refused). MeOS's HTML lists, entries, pages and images are out of scope.
- **Data.** The session's competition and day, or `event=<identifier>` (`EventIdentifier.IsValid`;
  `FindByIdentifierAsync` cached 30 s) `&day=N`; another competition without `day` = its day 1. Every build runs in
  `EditorScope.Enter(competition, day)`.
- **Cache** per `IDataChangeBus.Sequence` (any write anywhere, app data too, drops it): the days, the MOP document with
  the data it was built from (`MeosApiDay`), the IOF bytes, the `get=result` lists. One `Lazy` build per key is shared by parallel requests; a build does not take the request's token; a
  failure is not kept.
- **Settings** (`Models/MeosApiSettings`: `Enabled` off, `Port` 2009, `LanAccess` on, `Password` blank) are per machine:
  `AppSettingsRow.MeosApiJson` (app migration `MeosApi`), `IAppStore.Get/SaveMeosApiJsonAsync`,
  `IAppSettingsService.Get/SaveMeosApiSettingsAsync` (normalized: port 1…65535 else 2009, password trimmed).
- **Controller** `Presentation/Services/MeosApiController` (singleton; `App` starts it after the MCP server and stops it
  on exit):
  - serves when `Enabled` and the role is not Station; `IWorkspaceMode.Changed` reconciles (a station stops it, Local /
    Host starts it again); it restarts only when the port, the access or the password changed;
  - `State` (Off / Running / Failed / Station), `Port`, `Urls` (LAN addresses, then 127.0.0.1), `Error`, `StatusText`
    (`MeosApi.State.*`), the last 200 requests and `RequestsLastMinute`; `Changed` / `RequestServed` come off the UI thread;
  - `ApplyAsync(settings)` saves and reconciles (for the page);
  - activity log: «MeOS API: serving on port N …», «stopped», «could not start …»;
  - texts: «Header.Day», «IofExport.LegLabel» and `MeosApi.Index.*` in the window's language.
- **The tab** `Presentation/ViewModels/Pages/MeosApiViewModel` (singleton `ObservableObject`, `OnlineResultsViewModel.Api`;
  help `Help.OnlineResults.Api`): «Увімкнути API» applies at once (`ApplyAsync` on the pool, valid field edits go along);
  port / «Комп'ютери локальної мережі» | «Лише цей комп'ютер» / password apply on «Застосувати» (`IsDirty`); a warning
  for LAN without a password; the state line = `MeosApiController.StatusText`; «Адреси для табло» = `Urls` + the
  `?get=iofresult` / `iofstart` / `difference=zero` examples (with `&pwd=`), open / copy; the requests of the last
  minute + the last 50; the firewall row = `IStationDiagnostics.RunHostChecksAsync(port)`'s `firewall-rule` check (its
  «remove rule» fix is replaced by «add rule» for the API port: the Windows check only asks whether a rule named
  «OrientPyx» exists, which may cover the host's port only); the station note when the role is Station. While it serves (or failed to start) it is the top-bar `OutputActivity`
  «API для табло» («порт N · запитів за хвилину: M», refreshed every 10 s; `canPause: false`; ⏹ switches it off, ⚙ →
  this tab). Controller events
  come off the UI thread and are folded into one posted refresh; untouched fields refill from the controller's
  settings (the window may read them after the tab was built).
- Tests: `Core/MeosApiTests` (every route on a real port, IOF against the XSD, the difference chain, the cache, 405 / 404 /
  401, the controller with a fake role).
