---
paths:
  - "**/*CustomField*"
  - "**/*ParticipantField*"
  - "**/*Import*"
  - "**/Controls/Roster/**"
---

## Additional participant fields

A competition can define its own participant fields: `CustomFieldDef`
(key PK, label, kind Text|Number|Bool|Choice, choice options + synonyms as JSON, source `user`/`plugin:<id>`) and
`ParticipantFieldValue(ParticipantId, Key, Value)` in `event.db`. Values are participant-level, deleted with the
participant (`DeleteParticipantAsync`, delete-all, import clear-first) and with the field. The domain model is
`CustomField` (BusinessLogic/Models) — `Normalize` is the single place a raw value becomes the stored one (choice
synonym → value via `TextKey`, number comma/dot), `IsInvalid` drives the red cell. Service API on
`ICompetitionEditorService`: `Get/Add/Update/DeleteCustomFieldAsync`, `SetParticipantFieldAsync`,
`EnsurePluginFieldsAsync` (a plugin's `AddParticipantField` fields are created when its discipline is first used).
Both participant tables add one `field.<key>` column per field (`Controls/Roster/CustomFieldColumns.cs`, binding the
row's `Fields[key]` cell VM); export and the statement pick them up. CSV/Excel import maps onto `ImportTarget`
(string-keyed: built-ins by their old enum names, `field.<key>`, `relay.teamNumber|teamName|leg`), remembers the last mapping per
header set (`ImportMappingRow` in `event.db`, app default in `AppSettingsRow.ImportMappingsJson`) and can create a new
field from a file column («+ Нове додаткове поле…»).

**The CSV / Excel mapping window** (`CsvMappingViewModel` / `CsvMappingView`, opened by `CsvImportFlow`): field rows on
the left, the file's first 20 rows on the right — a light column-major grid (an `ItemsControl` per column, fixed-height
cells, a target dropdown above each column), not a SheetTable: read-only, ≤ 20 rows, everything dies with the dialog
(the VM unsubscribes from the localization service on close). Both views edit one mapping (`CsvFieldMapping.SelectedColumn`;
the preview's `CsvPreviewColumn.SelectedTarget` follows it). «Перший рядок — заголовки колонок» (`HasHeader`) is set on
opening by `CsvHeaderDetector` (pure, BusinessLogic; a remembered mapping for row 1 means a header); off, the columns
are «Колонка N» (Excel: the sheet's letters, `CsvParticipantData.SheetFirstColumn`), row 1 is data
(`CsvParticipantData.WithoutHeader`, handed back as `CsvMappingResult.File`) and no mapping is applied or saved. Each
switch re-runs the automatic mapping for the rows the user has not touched (`CsvFieldMapping.IsManual`): the remembered
mapping (header only, as is, nothing guessed on top) → the header names (`CsvParticipantMapper.HeaderMap`) →
`CsvContentGuesser` (by values, scores documented on the class, each column / target once, marked «вгадано»; never over a
header match; a column of exactly 5 digits with no «0» = «Код ФСОУ», a «0» = chips; text with «ДЮСШ» = «ДЮСШ»; the competition's groups / clubs / regions via `ImportGuessContext`). `ImportTarget.FirstName` («Ім'я
(окремою колонкою)», a caption «Ім'я» matched whole) is appended to the surname by `BuildData`. `CsvParser` widens the
table to its widest row (a headerless file's first row may be shorter). The «?» is `Help.Participants.CsvImport`, shown
over the dialog (`ShowScreenHelpAsync` restores the previous dialog). The assistant's `import_file` still maps by header
names only (`AutoMap`).
The XML imports fill fields by name from `UofParticipant.Raw` (`GetImportFileFieldsAsync` → a checkbox each); an IOF
record adds typed keys (`IofEntryListReader`): `Contact:<type>` (every contact of the type, comma-joined; plain
`Contact` = the first), `Nationality` (code) / `Nationality:Name`, `Service:<service name>` (requested quantity) and
`Fee` (the assigned fee). `ImportField.Matches` also takes the part after `Contact:` / `Service:`, so a field named
«EmailAddress» or «Прокат чипа» matches. The IOF fees go to «Оплата» / «Підвищений внесок» (`UofParticipant.Payment` /
`PaysRaisedFee`, per race `Payments` / `RaisedFeeDays` → the day links in per-day payment mode), never to a field.
An OrientPyx file's own fields (`ua:Field key label kind`) come as `Raw` keys `Field:<label>` / `Field:<key>` plus their definitions
(`UofParticipantData.FileFields`): one the competition lacks is offered as «Створити додаткове поле…» and created by the import.
Also from IOF: a chip per race (`Chips`, `ChipOn(day)`), a `ResultList` read like a `StartList` (runners only,
`UofParticipantData.SourceKind` picks the window's message), and the `<Event>` header (`UofParticipantData.Event`) →
`FillFromIofEventAsync` fills only an empty name / dates / day dates (a checkbox, applied after the import).
Every XML import first classifies the root element (`XmlImportPages`) and, for another page's file, shows
`WrongXmlFileHint` («Import.WrongPage.*») instead of a format error.

**Before writing** every import (`ImportPreviewChecker` → `ImportPreviewChecks`, the preview's «Перевірте перед імпортом») points out new
groups with the one probably meant (`GroupNameMatch.Suggest`: «M21» → «Ч21»), repeated rows, chips and numbers. A group is found without
looking at spaces (`GroupNameMatch.Find`), a chip is stored without them (`ChipText.Clean`, at every store write), and a row the
ФСОУ code did not find is matched by name + birth year (`ImportPersonMatch`, shared by the store and the preview).

**System fields** «Стать» (`gender`), «№ команди» (`team_number`) and «ФСТ» (`fst`) are not `CustomFieldDef` rows: they
are the participant columns `Participant.Sex` / `ScoringTeamNumber` / `SportsSociety` shown as fields (`CustomField.SystemFields`, `IsSystem`;
`SystemFieldValues` merges their values into every field read; the store's field writers route a system key to the
column; a stray stored row of a system key is ignored). They cannot be added, renamed or deleted, a user field may not
take their names (`CustomField.ReservedLabels`), and a plugin declaring the key shares the column (its `FieldImport`
names/translations join the system ones while the plugin is on). Details: `.claude/rules/team-standings.md`. «ФСТ» is
free text kept as written (the FSOU base's code «О», «С», «ЗСУ»…): `UofXmlParser` reads UOF `<FST>` into
`UofParticipant.SportsSociety`, a CSV column maps onto `field.fst`; a blank never clears it; the migration
`ParticipantSportsSociety` moved a former additional field keyed `fst` / named «ФСТ» into the column.
