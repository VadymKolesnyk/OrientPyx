---
paths:
  - "**/*CustomField*"
  - "**/*ParticipantField*"
  - "**/*Import*"
  - "**/Controls/Roster/**"
---

## Additional participant fields

A competition can define its own participant fields (Р-13…Р-19 in `docs/plugins-plan.md`): `CustomFieldDef`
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

**System fields** «Стать» (`gender`), «№ команди» (`team_number`) and «ФСТ» (`fst`) are not `CustomFieldDef` rows: they
are the participant columns `Participant.Sex` / `ScoringTeamNumber` / `SportsSociety` shown as fields (`CustomField.SystemFields`, `IsSystem`;
`SystemFieldValues` merges their values into every field read; the store's field writers route a system key to the
column; a stray stored row of a system key is ignored). They cannot be added, renamed or deleted, a user field may not
take their names (`CustomField.ReservedLabels`), and a plugin declaring the key shares the column (its `FieldImport`
names/translations join the system ones while the plugin is on). Details: `.claude/rules/team-standings.md`. «ФСТ» is
free text kept as written (the FSOU base's code «О», «С», «ЗСУ»…): `UofXmlParser` reads UOF `<FST>` into
`UofParticipant.SportsSociety`, a CSV column maps onto `field.fst`; a blank never clears it; the migration
`ParticipantSportsSociety` moved a former additional field keyed `fst` / named «ФСТ» into the column.
