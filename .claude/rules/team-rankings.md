---
paths:
  - "src/**/*TeamRanking*"
  - "src/**/CombinedRankings*"
  - "src/**/ExtraResultColumn*"
  - "src/**/ResultProtocolData*"
  - "src/**/TeamComposition*"
  - "src/**/TeamControls*"
  - "tests/**/*TeamRanking*"
---

# «Заліки» of a rogaine: one team in several rankings

A rogaine team has a place in its own group and may have one in other groups' rankings (Ч65 also in Ч55, Ч45) and in additional
ones («Абсолют»). Set per day on «Змагання → Рогейн → Заліки» (`TeamRankingsViewModel`), never on «Групи». Only for a
discipline with `IDisciplineStrategy.UsesTeamRankings` (rogaine; a plugin follows its `BasedOn`).

- **Data**: `TeamRanking` (an additional ranking: name, order) and `TeamRankingGroup` (the teams of `GroupId` count in `RankingId`
  or in `TargetGroupId`'s ranking; `ScoresPoints` — the group's «Очки» are by it; no such row = by its own). A group's own ranking
  is never stored. One store writer, `IEventStore.ChangeTeamRankingsAsync(TeamRankingChanges)`, touches only what is listed.
  Deleting / merging a group and deleting a day clean both tables.
- **Rules**: `TeamRankingRules.Resolve(snapshot, …)` is the only reader (calculator, page, readiness, outputs). An added group
  counts only under equal conditions — discipline, controls with their points, time limit, penalty, max. lateness, punch interval
  (`TeamRankingMismatch`); otherwise it is in `Rejected`: a red cell and the readiness error `TeamRankingConditions`.
- **Calculation** (`CombinedRankings`, inside `DayResultsCalculator`): each combined ranking is one more `Rank` pass over scratch
  copies. `ParticipantDayResult.Place` = the place in the own group's ranking **with the added teams**; the other places are
  `ExtraPlaces`. «Очки» by the chosen ranking with the rule of the team's own group. Ranks are awarded in the ranking of every
  group with a rank level, the highest is kept. Without rows in the tables nothing runs and results are unchanged.
- **Outputs**: `ResultProtocolData.Groups` lists every runner once — anything that counts runners (team standings, MOP, plugin
  reports, the assistant, online) reads it. `Sections` is what a results list prints: a group with added teams becomes its whole
  ranking, the additional rankings follow (`IsCombined`, rows with `OwnGroup` and that ranking's place). Protocol, winners,
  monitor and the IOF result list read `Sections`. «Група» / «Інші заліки» are `ExtraResultColumn.RankingGroup` / `RankingPlaces`
  (compared by reference), present only on a day with a combined ranking.
- **Suggestion**: `TeamRankingSuggestion.For` goes by the group names (`GroupName.Parse`, `Group.AgeLimits`).

**Composition** (`TeamComposition`, `CompetitionEditorService.CompositionOf`): 2–3 runners, 16+, a man and a woman in МІКС, an adult
from 12 h on, ages on the day of the start (`AgeOnDayRule`; a «1 січня» birth date = only the year is known). It warns («Склад» on
«Команди», readiness) and never changes a result.

Tests: `Core/TeamRankingsTests`, `Core/TeamCompositionTests`, `Core/RogaineRulesTests`, `Ui/TeamRankingsUiTests`.
