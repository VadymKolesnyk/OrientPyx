---
paths:
  - "src/**/*TeamStanding*"
  - "src/**/GroupName*"
  - "src/**/SexRules*"
  - "src/**/SystemField*"
  - "src/**/RelayComposition*"
  - "src/**/GroupPointsRule*"
  - "src/**/Readiness/**"
  - "tests/**/*TeamStanding*"
  - "tests/**/SexAndTeamNumber*"
  - "tests/**/RelayComposition*"
  - "docs/team-standings-plan.md"
---

## Overall team standings («Загальнокомандний залік»), «Стать», «№ команди», relay composition

Plan, decisions and the deviations made while implementing it: `docs/team-standings-plan.md` (implemented 2026-12-17);
user page `website/content/after/team-standings.md`.

- **Group names** — `Models/GroupName.Parse` is the one reader of a group name: `(Sex, Age | AgeSum, Suffix)`; a single
  letter Ж/W/Ч/M (folded through `TextKey`) must be followed by a digit, МІКС/MIX may be followed by a space; a number
  < 100 is an age, ≥ 100 an age sum (≤ 6 digits). Everything that reads a sex or an age from a name goes through it:
  `Group.DeriveAgeWindow` (no window for an age sum — «Ж135» has no red dates), `Group.DeriveMinAgeSum`,
  `SexRules.OfGroup`, `RelayComposition`, `TeamStandingTemplates.Matches`. The `GroupMinAgeSum` migration's SQL
  mirrors its prefixes.
- **«Стать» / «№ команди» are system fields** (so is «ФСТ» — `.claude/rules/custom-fields.md`): participant columns (`Participant.Sex`, `ScoringTeamNumber`) shown and
  edited as the fields `gender` / `team_number` (`CustomField.SystemFields`, `Source = "system"`, never stored in
  `CustomFieldDefs`). Every reader of fields sees them through `SystemFieldValues.With/Of` — the tables, outputs,
  plugins' `Participant.Field("gender")`, the import's merge; every writer of a system key writes the column
  (`IEventStore` field methods check `CustomField.IsSystemKey`). Values: `SexRules.Parse` (its word lists; the
  `ParticipantSexAndTeamNumber` migration keeps its own frozen copy), `CustomField.ParseTeamNumber` (> 0; blank ≠ 1).
  A blank sex is filled from a men's/women's group whenever the participant is put into one (store) and by «Дії ▾ →
  Заповнити стать за групою» (`FillParticipantSexFromGroupsAsync`, one undo step); never overwritten. The import:
  UOF `Pol` / IOF `sex` / UOF `RelayLeg` (a region team's number — the region loses the suffix, «м.Київ8» → «м.Київ» №8;
  `UofXmlParser` header) are read by the parsers into `UofParticipant.Sex/ScoringTeamNumber`; a CSV column maps onto
  `field.gender` / `field.team_number` with `CustomField.SystemImport` names, plus the names and translations of every
  switched-on plugin declaring the key (`CompetitionEditorService.ImportFields` → «учениця» of «Пліч-о-пліч»).
  «Стать»/«№ команди» and their synonyms are reserved labels for user fields.
- **Settings**: `TeamStandingsSettings` (several `TeamStanding`s: team by Region/Club/ДЮСШ + «№ команди», groups,
  counted days in column order, n individual + N team results a day, tie-break, max members, document, header,
  `PublishOnline`) as JSON in the singleton `TeamStandingsSettingsRow` (`Get/SaveTeamStandingsSettingsAsync`; reading
  reconciles the days — a new day is counted, a removed one dropped). Templates «КЧУ…» (`TeamStandingTemplates`) set the
  numbers and the groups by name, never a points rule.
- **Calculation**: `GetTeamStandingsDataAsync(dayIds)` reads each day's protocol data (`ReadResultProtocolDataAsync` —
  the places and «Очки» the protocols print) into `TeamStandingsSection`s by `CompetitorModel` (Individual entries;
  Team/TeamWithLegs team entries — never a discipline id), with `GroupPointsRule` (the calculator's own lookup) for the
  «група без правила» warning. `TeamStandingsBuilder` (pure, public, `ITeamStandingsBuilder`) adds up: per day the best
  n individual + the best N team results of each `TeamKey(EntityId, Name, Number)`; a team result counts only when every
  member is of that team, else it is a «збірна» (`MixedTeams`, no points); every relay/rogaine member is a member of their
  own team, and a team result's points are split equally between its runners (`Shares`, to the cent) in their day cells
  (`TeamStandingCell.TeamShare`); tie-breaks by counted places; a team without a counted point is last, no place; a team
  over `MaxMembers` is out of competition (no place, at the very end, after the pointless teams) unless `OversizedInCompetition` holds its
  `TeamKey.Id` (the page's «поза конкурсом» tick). Points to 2 decimals.
  Golden: `tests/OrientPyx.Tests/Golden/team-standings.result.json` (`TeamStandingsGoldenTests`).
- **Outputs**: `TeamStandingsDocumentBuilder.BuildSummary` → `ResultProtocolDocument` (`ProtocolPreviewTable`, the .docx
  protocol writer); `BuildList` → `SummaryProtocolDocument` in the «по сумі днів» format (a block per team, «Разом» bold,
  «-» = not counted (also a member's sum with nothing counted), kept on one page; `SummaryPreviewTable`, `DocxSummaryProtocolWriter`); page `TeamStandingsViewModel` («Результати →
  Загальнокомандний залік»). The assistant: `team_standings` in `ResultTools`. Online: `GetOnlineTeamStandingsAsync` →
  `OnlineResultsSnapshot.TeamStandings` → `team_standings` table (`oc` = out of competition) + `display_config.teamStandings`
  (`docs/online-snapshot.md`, `.claude/rules/outputs.md`).
- **Readiness** (warnings): `SexOutOfGroup` (a man in a women's group — `SexRules.Violates`), `MixedScoringTeam` (a team
  result of a counted standing day whose members are of different teams), `ScoringTeamTooLarge` (participants with links
  in the standing's groups on its counted days), `RelayAgeSumTooLow` / `RelayWithoutWoman` (`RelayComposition` over the
  runners on legs; age = competition start year − birth year; an unknown sex or year judges nothing). The «Склад» column
  on «Команди» shows the same `RelayComposition`; results never change because of it.
- **Veteran relays**: `Group.MinAgeSum` («Мін. сума віку» on «Групи», relay days only) — from the name on creation and
  on «Перерахувати обмеження по роках», editable.
