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
make it render every row. (The old `SheetDataGrid` + `Avalonia.Controls.DataGrid` package were
removed in favour of this.)

Columns are built **in the View's code-behind**, not in XAML. Use the fluent `SheetColumnBuilder`
(`Controls/Sheet/`) to declare columns — `Text(...)` (optionally a numeric `mask`, `enabledPath`,
`opacityPath`, or rental-chip highlight), `Combo(...)`, `Date(...)`, `Custom(...)` for an arbitrary
cell, and `DeleteAction(...)` for the trailing delete column — then assign `Sheet.Bands = builder.Bands`.
Rebuild the bands on a language change and whenever the visible column set changes (headers are baked
into the band model at build time). Wire keyboard delete via the table's `DeleteRequested` event (Delete, and on macOS also Cmd+Backspace — Option+Cmd+Backspace
skips the confirmation; `PlatformKeys.IsDeleteRowKey`; raised only for a single selected cell — over a range of several
cells Delete / Backspace clear them instead, `SheetTable.Clear.cs`: a column's own `CanClear` / `Clear` first (the group →
«без групи», the runner stays on the day: `ClearGroup` on the day row / roster cell, never the list's «не бере участі»),
else text / date → empty, flag → off, an option list → its `ISheetEmptyOption` (none ⇒ kept: a status), a cell its row
disables (`SheetColumn.EnabledPath`) kept, one `UndoGesture`; a right-button check goes through `PlatformKeys.IsContextPress` /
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
joins it with `SheetFillBatch.Track`, skips a held value without asking and reports all skips in one toast. A paste path
must end on a writable `string` (`SetStringPath` also writes a `DateTimeOffset?` from dd.MM.yyyy — «ДН») or, for
`CheckPaste`, a `bool`; any other type wrote nothing while the dot showed (`EveryPasteColumnOfBothParticipantTablesTakesTheWrite`). Writes go through the paste writers (`WriteFillCell`) as
one `UndoGesture` («Undo.Label.Fill»), and the filled block becomes the selection (`tests/Ui/SheetFillHandleTests`).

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
Because a row scrolled back is built anew, the selection is re-applied by the cells themselves: `SheetCell` calls
`SheetTable.OnCellRealized` on attach / DataContext change (the range wash; the anchor cell takes the focus back from the
table, with `BringIntoViewOnFocusChange` off so a half-visible anchor doesn't jerk the scroll). `ContainerPrepared` is
too early — the row's cells don't exist yet (`tests/Ui/SheetScrollBackSelectionTests`).

Column widths are content-sized then user-resizable; explicit fixed widths are set via the builder's
`width:` argument. There is no star/`*` sizing — the table left-aligns content-width columns and
scrolls horizontally.

The header follows the body's horizontal offset and nothing else: its sort buttons are `Focusable = false` (Tab stays
on the cells) and `SheetHeaderPanel` swallows `RequestBringIntoView`, so no header cell scrolls it off its columns.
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
