---
paths:
  - "src/OrientPyx.Presentation/Controls/**"
  - "src/OrientPyx.Presentation/Views/**"
  - "tests/OrientPyx.Tests/Ui/**"
---

## Editable tables (SheetTable)

Every spreadsheet-style screen (control points, groups, days, chips, and the participant roster)
uses the one shared `controls:SheetTable` (`Controls/Sheet/`), wrapped in a
`Border Classes="card" ClipToBounds="True"`. It is a purpose-built control — **not** an Avalonia
DataGrid — with a virtualized `ListBox` body and a code-built header; it owns its own scrollbars.
The shell hosts pages **without an outer ScrollViewer** (see `ShellView.axaml`) so the table keeps
a bounded height and scrolls internally; an outer ScrollViewer would hand it infinite height and
make it render every row. A page or dialog body with other content around the table goes into `FitScroll` + `FillPanel`
(`Controls/FitScroll.cs`): the child marked `FillPanel.Fill` gets the remaining height but at least its `MinHeight`, and
only below that the body scrolls. Every screen must work in the smallest window (760×480) and at 160% in
the default one (1000×640, i.e. 625×400 of the interface's own pixels). **The interface size is always the chosen one** (the
user's decision, 2026-12-28), never held back on a small window: `DialogHost` narrows a dialog to the window, and below the least room
(`RoomScroll` in `MainWindow.axaml`: pages 600×300, dialogs and overlays 520×320) the content keeps that size and scrolls. **Little room** (`Controls/Compact`: under 900×600 of the interface's
own pixels, so a large interface size counts): the window gets the class `compact` (smaller paddings, `App.axaml`),
`DialogHost` gives a large dialog the whole window (a short question stays a card; of the dialog and the settings / «Про програму» /
«Спільна робота» overlays the one opened last lies on top — `MainWindowViewModel.Overlays.cs`, `Ui/OverlayOrderTests`), and under 900 wide a page's top buttons
show their short caption — a `controls:ShortLabel` with `Full` and `Short` (`Common.Short.*`), used for every new «+ Додати…»
button. Tests: `Ui/CompactUiTests`, `Ui/DialogFitTests`. (The old `SheetDataGrid` + `Avalonia.Controls.DataGrid` package were
removed in favour of this.)

Columns are built **in the View's code-behind**, not in XAML. Use the fluent `SheetColumnBuilder`
(`Controls/Sheet/`) to declare columns — `Text(...)` (optionally a numeric `mask`, `enabledPath`,
`opacityPath`, or rental-chip highlight), `Combo(...)`, `Date(...)`, `Custom(...)` for an arbitrary
cell, and `DeleteAction(...)` for the trailing delete column — then assign `Sheet.Bands = builder.Bands`.
A button in a row is made by `RowButtons` (`Icon` — a 24 px square with a Lucide icon and a tooltip, `Cell` + `ColumnWidth(n)` for «Дії»; text = classes
`ghost rowButton`), never `Button.small` (32 px): a row is 28 px + the gridline and nothing in it may be higher (`tests/Ui/RowButtonsTests`).
Rebuild the bands on a language change and whenever the visible column set changes (headers are baked
into the band model at build time). Wire keyboard delete via the table's `DeleteRequested` event (Delete, and on macOS also Cmd+Backspace — Option+Cmd+Backspace
skips the confirmation; `PlatformKeys.IsDeleteRowKey`; raised only for a single selected cell — over a range of several
cells Delete / Backspace clear them instead, `SheetTable.Clear.cs`: a column's own `CanClear` / `Clear` first, before
`EnabledPath` (the group → «без групи», the runner stays on the day: `ClearGroup` on the day row / roster cell, never the
list's «не бере участі»; a collapsed roster block's merged cell — chip, payment, start time, the flags, the status, the
group — empties every open member day it can, «різні» included, a closed day keeping its own (the user's choice,
2026-12-21), `ParticipantRosterRowViewModel.ClearMerged` / `ClearGroups`; a merged column with no writer is skipped
silently, so give a new one its own), else text / date → empty, flag → off, an option list → its `ISheetEmptyOption`
(the status → «автоматично», `FinishStatusOption.IsEmpty`; none ⇒ kept), a cell its row disables (`SheetColumn.EnabledPath` —
on the roster's per-day leaves `Days[i].CanEditMemberFields` / `CanEditStatus`) kept, one `UndoGesture`; a right-button check goes through `PlatformKeys.IsContextPress` /
`IsContextRelease`, so Ctrl+click opens the same menus on macOS) and
per-row delete buttons via the `DeleteAction` callback (capture Ctrl in a tunnel `PointerPressed` to
support Ctrl+Click = skip confirm). `ChipsView.axaml.cs` is the simplest template; `GroupsView` shows
conditional columns + per-cell enabled/opacity; `CompetitionDaysView` shows a multi-button action cell.

The participant roster ("Мандатка") additionally needs a true two-tier (banded) header — per-day
columns under a spanning band label — which it builds with the roster-specific `RosterColumnBuilder`
/ `RosterCellFactory` (`Controls/Roster/`) and the table's `Days`/`Blocks` properties instead of `Bands`.

**Selection and row actions.** A press-drag / Shift+click / Shift+arrow selects an Excel-style cell range; **Ctrl+A**
selects the whole filtered, sorted view (outside a text edit). `SheetTable.SelectedRowItems` lists the rows the
selection covers whatever columns it spans. A page may give a table one **row action** — `RowActionLabel`
(rows → localized label, null = not offered) + `RowActionRequested` — shown in the cell context menu with the
«F8» hint and run by F8 over the selected rows (right-click outside the selection = the clicked row alone). The
roster uses it for **«Мандатку пройдено»** (`Participant.CheckedIn`, competition-level): the «Номер» cell turns
green (`DayColumnBuilder.CheckedInBrush`), the toggle marks all selected rows when any is unmarked, else clears
them, written by `SetParticipantsCheckedInAsync` (its own writer — `UpdateParticipantAsync` leaves the flag
alone, like `PaysRaisedFee`); the roster's `StatusInfo` adds «Мандатка: пройшли X з Y». No column of its own; the «Номер» column's filter has a «За станом» mode (`CheckedInStatus`).

**A row the user adds** is scrolled to and its first editable cell focused: every «Додати…» command calls
`ShowAddedRow(row)` (`PageViewModelBase`; a dialog sets its own `AddedRow`) after the row is in the collection, and the table
binds `AddedRow="{Binding AddedRow}"` — several tables of a page may, the one holding the row takes it. Filters / search hiding
the row are cleared (`RevealRow`). A one-time request (`ViewModels/AddedRow`), never for rows a reload, an import on a timer or a
chip read brings (that is `ShowRow`, which steals no focus). A new add command does the same. Tests: `Ui/AddedRowTests`.

**Fill handle** (`SheetTable.Fill.cs`, `SheetFillSeries`): a dot on the selection's bottom-right corner, drawn on the
template's `PART_FillLayer` (a `Canvas` over the body, clipped to its viewport) and placed from the realized corner cell on
every `LayoutUpdated` (subscribed only while attached) — never a part of a cell, and no field holds a row or a cell. Shown
on an open table, outside a live edit, when a column of the selection takes a paste (`PastePath` / `IsComboPaste`). Its
press is taken in the table's tunnel handler (so the focus stays on the anchor cell); a drag goes one way at a time, edge
auto-scrolls, shows a dashed outline + a value tip; Ctrl (⌥ on macOS, `PlatformKeys.IsFillToggle`) switches copy ↔ series;
a double click fills down to the last row of the view; Esc / a re-sort / losing the capture cancel. Values: a text column
gets `SheetFillSeries` (one number / time / date copied, a numbered text continued, several values continued only with a
constant step, else repeated); a combo or flag column only copies. A column of unique values (`SheetColumn.UniqueValues` /
`SheetColumnBuilder.Unique()` — «Номер», «Чіп» on both participant tables, the rental chip number) never gets a copy: a
series whatever the toggle, a blank source clears, anything else writes nothing. The writes run inside
`SheetFillBatch.Begin()`; a page whose uniqueness check comes later (`ParticipantsViewModel`: chip holder, taken number)
joins it with `SheetFillBatch.Track`, skips a held value without asking and reports all skips in one toast. A paste and a fill
skip a cell its row disables (`EnabledPath`), and a source cell holding several values (`SheetColumn.MixedPath` — a
merged «різні») gives nothing (tip «Sheet.Fill.Mixed»); a single value pasted onto such a cell is written straight to it.
The roster's collapsed blocks paste / fill through the row's merged setters (`RosterColumnBuilder.MergedPastePath`: chip,
payment, start time, «бонус», the flags; the group as a combo onto `CollapsedGroupValue`): every open day takes the value,
a closed one keeps its own (`SetOpenMemberDays`; `MemberMergedWritable` / `GroupMergedWritable` = some day is open) — a
«різні» cell included, overwritten (the user's choices, like Delete); typing still edits a merged cell only while the days
agree and none is closed (start time and «бонус» too, like the chip); bulk edit stays all-or-nothing. A paste path
must end on a writable `string` (`SetStringPath` also writes a `DateTimeOffset?` from dd.MM.yyyy — «ДН») or, for
`CheckPaste`, a `bool`; any other type wrote nothing while the dot showed (`EveryPasteColumnOfBothParticipantTablesTakesTheWrite`). Writes go through the paste writers (`WriteFillCell`) as
one `UndoGesture` («Undo.Label.Fill»), and the filled block becomes the selection (`tests/Ui/SheetFillHandleTests`).

**A cell's save writes its own column only.** The cells of a row are saved at once (Delete, paste, fill), so a service method
for one field must not read the row and write it back whole (`UpdateParticipantDayAsync` / `UpdateParticipantAsync`): it
returns the other cells' old values. Give the field its own store writer (`SetParticipantDayStartTimeAsync`, …;
`tests/Core/ConcurrentFieldWritesTests`).

**Cell controls must not be held by anything that outlives the row.** The body `ListBox` clears a container's content
when it recycles it, so every scroll (and every arrow key that scrolls) builds the rows it reaches anew; a row that
a long-lived object still references (the table, the page, a shared registry or options list) is never collected —
≈1 MB a row, ~6 GB on a host after an hour of «Мандатка» (2026-11-07). So no `table.GetObservable(...)` /
`registry.Changed +=` from a cell: push table-wide state onto the realised cells (`SheetLock.Apply`, called on build,
on `ContainerPrepared` and on `IsLocked` change), or subscribe only while the control is in the visual tree
(`ChipHighlight.Subscription`). Plain `Binding`s (DataContext or `Source =` an INPC/Avalonia object) are weak and fine.
`tests/Ui/SheetSelectionMemoryTests` (scrolling) and `tests/Ui/SheetArrowScrollTests` (arrow keys) guard it, on the roster
and the day grid.
For the same reason a key step to the row just past the viewport goes through `ScrollRowIntoView` (offset by a row,
then select), never a bare `_body.ScrollIntoView`: Avalonia scrolls to an unrealized row as a jump and rebuilds every
realized row — a whole screen of rows per arrow key at the bottom edge (`tests/Ui/SheetArrowScrollTests`).
The body `ListBox` has `AutoScrollToSelectedItem` off: it scrolled on every shift of the selected row's INDEX, so a reload
that reorders rows (RowSync moves — «Мандатка» after a Ctrl+Z) queued a jump per move and froze the window for a minute.
`SheetTable.ScheduleScrollToSelected` scrolls once, when another row is selected (`tests/Ui/SheetSelectionScrollTests`).
A press on a scrollbar (or the table's empty area) focuses the table, the nearest focusable ancestor; `SheetTable.OnGotFocus`
hands a pointer focus straight back to the anchor cell while its row is on screen, so dragging the scrollbar keeps the
current cell's outline (same tests).
Because a row scrolled back is built anew, the selection is re-applied by the cells themselves: `SheetCell` calls
`SheetTable.OnCellRealized` on attach / DataContext change (the range wash; the anchor cell takes the focus back from the
table, with `BringIntoViewOnFocusChange` off so a half-visible anchor doesn't jerk the scroll). `ContainerPrepared` is
too early — the row's cells don't exist yet (`tests/Ui/SheetScrollBackSelectionTests`).
**`SheetCell` has no template** (a `Decorator`): it paints `Background`, the selection `Wash` (:selected / :range) and the
gridline itself and adds the focus outline (`OutlineBrush`, :focus / :editing) as a child only while it is the current
cell. Every control in a cell is built again on each row a scroll reaches — the former six-control template made a
«Мандатка» row 290 visuals (now 116) and doubled the cost of a scroll step — so don't give the cell a template back or
wrap cell content in extra Borders/Panels. Pixel tests: `tests/Ui/SheetSelectionTintTests`, `SheetFocusRowHeightTests`.
A resting editable cell (`LazyEditCell`) draws its text itself — `Text` / `TextBrush` / `TextWeight` / `TextOpacity`, no
TextBlock child (a «Мандатка» row 116 → 98 visuals, the text shaped once) — where the TextBlock it replaced stood
(`tests/Ui/SheetTextCellTests` compares it with a read-only column's TextBlock pixel by pixel). Give its resting look
through those properties (`ChipHighlight.SetLabelRegistry` takes the cell too); tests read a cell's text through
`tests/Support/CellLabels`.
**Lazy rows** (`SheetTable.LazyRows.cs`, `SheetRow`): a row is built as a frame — its cells without their controls, as tall
as a filled row — and filled at once, or, when it comes while the body scrolls (within 300 ms of a vertical offset change)
or lies in the buffer off the screen, when the dispatcher is idle (rows on screen first, ~8 ms a pass): a scroll step
costs only frames and the text follows a moment later. `SheetCell.Content` fills its row first (Ctrl+C, typing, a click
read it); until a row has been filled after a rebuild of the columns the frame height is unknown and rows are filled at once
(low frames grew and pushed a just added row off the screen); `SheetCell.Child` doesn't (the lock pushed onto every realized cell). Only attached rows wait in the queue.
The body panel is `SheetRowsPanel`: `CacheLength` 0.25 (a buffer above and below the viewport, filled while idle), and
it stops Avalonia's `VirtualizingStackPanel` from rebuilding every row when its range reaches the top (it took row 0 as
the anchor without looking at the realized rows). Tests: `tests/Ui/SheetLazyRowsTests`, `SheetArrowScrollTests`.

Column widths are pixels, user-resizable: give every column its `width:` in the builder — the values and the header with its
sort button (≈ 35 px beyond the text) must fit; without it a column is `SheetColumn.DefaultWidth` (130) whatever its `minWidth`. The participant
tables keep dragged widths across a rebuild by column key (`ColumnWidths.Carry`, `tests/Ui/ColumnWidthCarryTests`). There is no star/`*` sizing — the table left-aligns content-width columns and
scrolls horizontally. The header's resize grip (`SheetColumnGrip`) measures the pointer on the table, never by `Thumb.DragDelta`: a thumb riding the
edge it moves counts the same pixels again whenever moves outrun the layout (`tests/Ui/SheetHeaderTests`).

The header follows the body's horizontal offset and nothing else: its sort buttons are `Focusable = false` (Tab stays
on the cells) and `SheetHeaderPanel` swallows `RequestBringIntoView`, so no header cell scrolls it off its columns.
A column much narrower than its name draws a short one (`SheetColumn.ShortHeader` from `ShortHeaders`: «№», «Старт», «П/К», «Рез.», «Міс.», «Відст.»); the tooltip,
the columns picker, copies and exports keep the full `Header`.
A header name trims with «…» only in a slot of `SheetHeaderLabel.EllipsisMinWidth` (80 px) or more and is clipped in a
narrower one (`tests/Ui/SheetHeaderTests`).

A table **persists its view** (column order, width, hidden set) in two layers, wired by setting
`LayoutKey` (a stable id, e.g. `"participants.day"`) and `LayoutStore` (`ITableLayoutStore`, a
singleton) on the `SheetTable` — every table in the app sets both.

- **Per competition** — `events/<id>/views.json`, one JSON object keyed by table id. Written
  automatically on every hide/reorder/resize, reloaded on build. No-op when no competition is selected.
- **Application default** — `views-default.json` in the data root (`AppDatabasePaths.BaseDirectory`,
  so it follows the installed build's redirected root). Written only when the user picks «Зберегти
  вигляд для наступних змагань» in the table's columns menu, and only for that one table. A
  competition with no view of its own seeds from it.

`Load` returns the competition's own entry, else the app default. The columns menu also offers
«Скинути вигляд таблиці» (`SheetTable.ResetLayout`), which drops the table's entry in *both* layers and
restores the widths the columns were built with. Both files are sanitised on read (blank/duplicate
keys, implausible widths dropped; an entry left with nothing reads as "no layout"), so a hand-edited or
stale file always falls back to the build default rather than breaking the table.
