# Плагін «Пліч-о-пліч» — план

Джерела: Додаток №9 до Регламенту «Умови проведення Заходів зі спортивного орієнтування» (сезон 2026–2027) і
«Чекліст з алгоритму складу шкільної команди». Естафету (пп. 2.4–2.7, 5.5–5.6) **не реалізуємо**.

Термінологія: «бали» документів = **«Очки»** програми (за місце в протоколі). Не плутати з «Балами» програми (бали
КП у форматах «за вибором»/рогейн).

## 1. Зафіксовані рішення

| Питання | Рішення |
|---|---|
| Модель | **Змагання = сезон, день = етап.** Кожна група на етапі біжить одну дисципліну (різним групам можна дати різну через перевизначення дисципліни групи). Двох особистих дисциплін для однієї групи на одному етапі не підтримуємо. |
| Очки за місце | **Дисципліна плагіна сама дає Очки** (розширення SDK, API 6). Правило «Очки» не потрібне. |
| Таблиця | **Редагується** в «Плагіни → Пліч-о-пліч», **одна на сезон** для обох дисциплін і звітів. За замовчуванням 1 → 100, 2 → 95, 3 → 90, 4 → 85, далі −1 за місце; з 89-го місця і далі — **0**. Рівні місця — рівні очки. |
| «П/К» | **Повністю ігноруються**: ні в суму, ні в перевірку складу. |
| Порушення допуску дитини | **Лише попередження** (мандатний звіт + червона колонка в результатах). Місце не знімаємо. |
| Перевищення верхніх лімітів (>4 у групі, >12/8, >4 учнів 7–8 кл.) | **Лише попередження**, команда лишається в заліку. |
| Нестача складу (п. 2.3: <2 у групі, немає учениці в групі, немає учня в команді, відсутня група) | **Лише попередження.** Плагін сам нікого не виводить із заліку. |
| «Поза заліком» | **Ручний список** у налаштуваннях звіту «Залік етапу» (день): школа + вікова група. Такі команди — після всіх, без місця, за спаданням суми. |
| Школа | Поле **«Клуб»**. |
| Групи | **Строгі назви** `Ч5-6`, `Ж5-6`, `Ч7-8`, `Ж7-8`, `Ч9`, `Ж9`, `Ч9-10`, `Ж9-10`, `Ч11-12`, `Ж11-12` (без урахування регістру, пробілів, виду дефіса/тире, схожих латинських/кириличних літер — `TextKey`). Інші назви — не в заліку, попередження в мандатному звіті. |
| Стать і клас | Окремі поля плагіна «Стать» (Ч/Ж) і «Клас» (5–12), що **заповнюються з CSV** за назвами колонок. XML не цікавить. |
| «За вибором» | На основі вбудованої **«За вибором по кількості КП»** (ScoreByCount). |
| Сезонні перевірки (40 на сезон, п. 1.3) | **Не робимо**, лише заявка етапу. |
| Сезонний залік | **Так**, проста сума етапів; етап «поза заліком» = 0 (позначка «п/з»); нічия — більше перших місць команди на етапах, потім других…, далі спільне місце. |

## 2. Розширення SDK: дисципліна дає Очки (API 6)

**SDK** (`src/OrientPyx.Plugins.Sdk`):
- `Discipline.AwardsPoints` (`virtual bool`, за замовчуванням `false`) — дисципліна сама нараховує Очки; правило «Очки»
  групи для неї ігнорується.
- `Discipline.Points(PointsContext ctx)` (`virtual decimal?`, за замовчуванням `null`).
- `PointsContext`: `Row` (`ResultRow` з місцем після ранжування), `Group`, кількість учасників групи / стартувавших /
  фінішувавших (як у `PointsRuleInput`), лідер (час/бали), `Settings`.
- `Discipline.SharesSettingsWith` (`virtual string?`, за замовчуванням `null`) — id іншої дисципліни **того самого
  плагіна**, чиї налаштування ця дисципліна використовує (її власні `Settings` тоді ігноруються). Ядро:
  `IDisciplineStrategy.SettingsOwnerId` → `DisciplineSettings.Resolve(ownerId, defs …)` (параметр `ownerId` там уже є);
  сторінка налаштувань плагіна не показує окремої картки для такої дисципліни (лише підпис «спільні з …» у картці
  власника); `ReportGroup.Settings` теж бере налаштування власника. Невідомий / чужий id → власні налаштування.
- `AdjustContext.Group` (`string`, назва групи) — потрібна колонці «Допуск» (§3.2): з усіх хуків лише `AdjustTime`
  повертає значення `ResultRow.Set` у результат (`Rank` повертає тільки `Place`), а групи `AdjustContext` зараз не має.
- `ApiVersion.Current = 6`; `AssemblyVersion` не змінюємо (лише додавання).

**Ядро**:
- `IDisciplineStrategy`: `bool AwardsOwnPoints`, `decimal? OwnPoints(PointsContext)`, `DisciplineId SettingsOwnerId`.
  Вбудовані (`DisciplineStrategyBase`, `UnknownDisciplineStrategy`) → `false` / `null` / `Id`. У
  `PluginDisciplineStrategy` — під захистом (виняток → без очок, банер `PluginRuntimeErrors`).
- `DayResultsCalculator.AwardPoints`: прибрати ранній `return` при порожньому каталозі правил; для групи, чия
  стратегія `AwardsOwnPoints` (лише `CompetitorModel.Individual`), Очки рахує дисципліна — **навіть без правила**,
  правило групи ігнорується; умови ті самі (лише OK, не П/К, не `UnrankedReason`). `AwardRelayPoints` не чіпаємо.
- Показ Очок **перевірено**: протокол Word (`ResultProtocolBuilder`), монітор і онлайн беруть `Result.Points`, від
  правила не залежать. Лише сторінка «Онлайн» (`OnlineResultsViewModel.UpdatePointsRuleStatus`) попереджає «колонка
  буде порожня», коли правил немає → рахувати групу, чия дисципліна `AwardsOwnPoints`, як таку, що має очки.
- Сторінка «Групи»: для групи з такою дисципліною вибір правила неактивний з підказкою «Очки дає дисципліна».
- Мережа: розрахунок локальний на кожній машині, мережевих інтерфейсів не торкаємось (`RpcContractTests`,
  `NetworkProtocol.Version` без змін); станції потрібен той самий плагін — як і для будь-якої дисципліни плагіна.

**Документи/тести**: `website/content/plugins/api.md` (нові типи — `PluginDocsTests`), сторінка контракту дисципліни,
рядок про API 6 у `CLAUDE.md` і `.claude/rules/plugins.md`; тест у `tests/.../Core/PluginDisciplineTests.cs`
(очки дисципліни без правила; виняток → без очок; правило ігнорується).

## 3. Плагін `plugins/PlichOPlich`

- `PlichOPlich.csproj` (як у `WeightedRelay`), додати в `plugins/OrientPyx.Plugins.sln` і як `ProjectReference` у
  `tests/OrientPyx.Tests.csproj`. Підпис — за шаблоном `plugins\<Name>\<Name>.dll` у `SigningRules.ps1` (перевірити
  `artifact-configuration.xml`).
- `PluginInfo("plich", "Пліч-о-пліч", "1.0", MinApiVersion: 6)`.

### 3.1 Поля учасника (CSV)
- `gender` «Стать» — ключ той самий, що в «Зваженій естафеті» (за Р-17 поле з однаковим ключем спільне, тож обидва
  плагіни бачать одне поле). `FieldKind.Choice("Ч", "Ж")`, `FieldImport.From("Стать", "Стать (Ч/Ж)", "Sex", "Gender")` з
  перекладами: `ч/м/ю/учень/хлопець/чоловіча → Ч`, `ж/д/учениця/дівчина/жіноча → Ж`.
- `grade` «Клас» — `FieldKind.Number`, `FieldImport.From("Клас", "Клас навчання", "Grade")`.
- Обидва в `RequiredFields` дисциплін (колонки на сторінці учасників). Поле створюється, щойно змагання використовує
  дисципліну плагіна або CSV-імпорт приносить значення.

### 3.2 Дисципліни
- `plich.set` «Пліч-о-пліч: заданий напрямок» — `BasedOn = SetCourse`.
- `plich.choice` «Пліч-о-пліч: за вибором» — `BasedOn = ScoreByCount`.
- Обидві: суддівство й ранжування — як у вбудованої; `AwardsPoints = true`, `Points` = таблиця з налаштувань.
- Налаштування (`SettingScope.Competition`) оголошує `plich.set`; `plich.choice` має `SharesSettingsWith = "plich.set"`:
  - `Setting.Table("points", «Очки за місця», колонки «Місце» | «Очки»)` — за замовчуванням 1→100, 2→95, 3→90, 4→85;
  - `Setting.Decimal("step", «Далі мінус за кожне місце», 1, min: 0)`.
  Очки = значення з таблиці для місця; після останнього рядка — останнє значення мінус `step` за кожне наступне
  місце, не нижче 0. Порожня/зламана таблиця → значення за замовчуванням.
- Колонка результатів «Допуск» (`ColumnKind.Text`, `Problem` — червоне тло, `Online = false`): текст порушення
  дитини (§3.4), порожньо коли все гаразд. Значення ставить `AdjustTime` (`ctx.Row.Set`, група з `ctx.Group`), тож
  колонка заповнюється **лише для фінішерів з OK**; повна перевірка всіх заявлених — у мандатному звіті.

### 3.3 Спільні правила (`PlichRules`, чисті функції)
- `ClassifyGroup(name)` → (стать протоколу, група учасників `5-6|7-8|9|9-10|11-12`, вікова група `5–9|9–12`) або null.
- `PointsForPlace(place)`.
- `CheckChild(participant, group)` → список порушень.
- `CheckTeam(members, ageGroup)` → список попереджень (склад за п. 2.3 і верхні ліміти).
- `ScoreTeam(...)` → кращі N, нулі, сума, вектор місць для п. 5.9.

### 3.4 Перевірки дитини (попередження)
- не заповнено «Стать» або «Клас»;
- клас < 5 (п. 1.4);
- клас не відповідає групі (пп. 1.5, 1.7): `5-6 → 5–6`, `7-8 → 7–8`, `9 → 7–9`, `9-10 → 9–10`, `11-12 → 11–12`;
- учень (Стать = Ч) у групі `Ж…` (п. 1.9); учениця в групі `Ч…` — дозволено (п. 1.8), без попередження;
- група з нестрогою назвою — «група не в заліку».

### 3.5 Перевірка команди (школа × вікова група, учасники дня без П/К)
Група учасників = обидва протоколи (Ч і Ж) разом; учениця — за полем «Стать», не за групою.
Усе нижче — **попередження**; виведення із заліку — лише вручну (§1).
- Склад (п. 2.3): у будь-якій групі учасників вікової групи < 2 осіб (зокрема відсутня група); у групі немає
  жодної учениці; у команді немає жодного учня.
- Ліміти: у групі > 4; разом > 12 (5–9) / > 8 (9–12); учнів 7–8 класів > 4 (5–9, п. 1.6 — разом із
  заявленими в групу «9»).
- Рішення — за заявкою (усі учасники дня), не за фінішем.

## 4. Звіти

1. **«Мандатна перевірка»** (`ReportScope.Day`). Розділ на школу × вікову групу: підсумок «без зауважень» /
   «є зауваження» + попередження (п. 2.3, ліміти), позначка, якщо команду вже внесено в ручний список «поза заліком»; рядки — кількість у кожній групі учасників (усього / учениць), далі діти з
   порушеннями. Налаштування «Лише з проблемами».
2. **«Залік етапу»** (`ReportScope.Day`). Розділ на вікову групу. Колонки: Місце, Школа/учасник, Група, Місце в
   протоколі, Очки. Рядок-заголовок команди (місце, школа, сума), під ним — зараховані N (6 для 5–9, 4 для 9–12)
   кращих результатів незалежно від протоколу, порожні позиції «—» з 0. Порядок: сума ↓, потім п. 5.9 (кількість 1-х,
   2-х… місць серед зарахованих), далі спільне місце. Потім команди з ручного списку «поза заліком» за сумою, без
   місця. Налаштування звіту (`SettingScope.Day`): таблиця «Поза заліком» — колонки «Школа» (як у полі «Клуб») і
   «Вікова група» (`5-9` / `9-12`). Назва школи, якої немає серед учасників дня, — примітка під таблицею.
   Очки беруться з `ReportResult.Points`; якщо їх немає (група на вбудованій дисципліні), рахуються з `Place` за
   тією ж таблицею (з налаштувань будь-якої групи дня на дисципліні плагіна, інакше — за замовчуванням). Естафетні групи пропускаються.
3. **«Залік сезону»** (`ReportScope.Competition`). Розділ на вікову групу; колонки: Місце, Школа, по колонці на кожен
   день (сума етапу або «п/з»), Разом. Нічия — кількість 1-х, 2-х… командних місць на етапах, далі спільне місце.

Усі три друкуються/експортуються у Word стандартним механізмом звітів плагіна.

## 5. Тести (`tests/OrientPyx.Tests/Core/PlichOPlichTests.cs`)
- Таблиця очок: 1–4, 5, 88, 89, 120; рівні місця; змінена таблиця і крок; порожня таблиця → за замовчуванням.
- Ядро: `SharesSettingsWith` — «за вибором» бачить таблицю «заданого напрямку»; чужий/невідомий id → власні.
- Розпізнавання назв груп (регістр, пробіли, тире, латиниця «Ч»/«X»-подібні).
- Контрольні приклади чекліста: 5–9 `2+2+2` — без попереджень; 9–12 `2+2` — без попереджень; 5–9 `4+4+0` —
  попередження «відсутня група 9»; 9–12 `4+0` — попередження «відсутня група 11-12»; 9–12 `4+2`, обидва 11–12 не
  фінішували — без попереджень, 4 кращі + нулі; 5–9 `4+2+2` з двома
  семи-восьмикласниками в групі «9» — 7–8 рівно 4, без попередження.
- Учениця в протоколі «Ч» зараховується команді й рахується як учениця групи; учень у «Ж» — попередження.
- П. 5.9: розв'язання нічиєї за кількістю місць; повна рівність — спільне місце.
- Ручний список «поза заліком»: команда в кінці без місця; у сезоні цей етап = 0; нічия сезону за місцями на етапах.
- П/К ігнорується повністю.

## 6. Документація
- Сторінка для організаторів у `website/content/` (українською): назви груп, колонки CSV, дисципліни, звіти, що
  перевіряє і чого не перевіряє плагін (сезонна заявка, документи, естафета).
- Рядки плагіна uk-UA + en-US.

## 7. Порядок робіт
Детально — §10 (implementation plan).

## 8. Поза межами
Естафета; сезонна заявка (40 осіб, п. 1.3, строки); документи учасників; дві особисті дисципліни для однієї групи
на одному етапі.

## 9. Перевірка по коду (що вже є і що треба додати)

| Потреба | Стан у коді | Висновок |
|---|---|---|
| Поля «Стать»/«Клас» з CSV | `IPluginBuilder.AddParticipantField(…, FieldImport)`; `GetImportFieldsAsync` пропонує поля ввімкнених плагінів як цілі CSV (колонка вибирається за назвою); `PrepareImportFieldsAsync` застосовує переклади значень і для CSV; `CreateImportedPluginFieldsAsync` створює поле, якщо файл приніс значення | ✅ без змін ядра |
| Поля без CSV | `EnsurePluginFieldsAsync` створює поля, коли змагання використовує дисципліну плагіна | ✅ (тому дисципліни потрібні) |
| Дисципліни на основі SetCourse / ScoreByCount | `BuiltinDiscipline`, `PluginDisciplineStrategy` | ✅ |
| Дисципліна дає Очки | `ResultRow` не має Points; `Rank` повертає лише `Place`; `AwardPoints` рахує тільки з правила і виходить, коли правил немає | ❌ → API 6 (§2) |
| Одна таблиця на дві дисципліни | Налаштування ключуються `DisciplineId`; `DisciplineSettings.Resolve(ownerId, defs, …)` вже приймає довільного власника; викликається через `Resolve(strategy, …)` у `DayResultsCalculator`, `CompetitionEditorService` (налаштування, read-out), `ReportDayOf` | ❌ → `SharesSettingsWith` (§2), зміна в одному місці `Resolve(strategy, …)` + сторінка налаштувань |
| Колонка «Допуск» | `AdjustContext.Row.Set` → `ParticipantDayResult.Extra`; групи в контексті немає; `Problem` дає червоне тло | ⚠️ → `AdjustContext.Group` (API 6); лише фінішери OK |
| Звіти етапу/сезону/мандатний | `Report` + `ReportScope.Day/Competition`; `ReportGroup.Results` — усі учасники групи дня з `Place`, `Points`, `OutOfCompetition`, `Participant.Club`, `Participant.Fields`; `ReportGroup.Teams` не порожній для естафети; `ReportGroup.Settings` через `Resolve(strategy…)` | ✅ |
| Таблиця «Поза заліком» у налаштуваннях звіту | `PluginReportViewModel` будує `SettingItemViewModel` з `EditTableAsync` — `Setting.Table` у звіті підтримується; `SettingScope.Day` у Day-звіті — окремо на кожен день | ✅ |
| Показ Очок у протоколі/моніторі/онлайн | Значення з `Result.Points`, правило не перевіряється | ✅; лише текст-попередження на «Онлайн» (§2) |
| Нічия п. 5.9, кращі N | Чисті обчислення в плагіні (`Toolkit.Ranking.AssignPlaces` для спільних місць) | ✅ |
| Збірка/реліз | `plugins/Directory.Build.props` → `artifacts/plugins/<Name>/<Name>.dll`, `build/publish.ps1` копіює всі; `SigningRules.ps1` підписує `plugins\<Name>\<Name>.dll` за шаблоном | ✅ лише додати проєкт у `.sln` |
| Тести | `tests/OrientPyx.Tests.csproj` посилається на плагіни (`ProjectReference`), `PluginDisciplineTests.PluginsOnAsync(...)` вмикає плагін | ✅ |

## 10. Implementation plan

> **Стан (2026-12-09):** кроки 1–8 виконано. Код — `plugins/PlichOPlich/` (`Rules.cs`, `Disciplines.cs`, `Stage.cs`, `Reports.cs`), тести — `PlichOPlichRulesTests`, `PlichOPlichPluginTests`, `PluginApi6Tests`, документація — `website/content/guides/plich-o-plich.md`. Відкладено: неактивний вибір правила на «Групах» (крок 4.3).

### Крок 1. SDK, API 6
Файли: `src/OrientPyx.Plugins.Sdk/Discipline.cs`, `Contexts/Results.cs`, `Plugin.cs`.
1. `Discipline`: `public virtual bool AwardsPoints => false;`,
   `public virtual decimal? Points(PointsContext ctx) => null;`, `public virtual string? SharesSettingsWith => null;`.
2. `Contexts/Results.cs`: `public sealed class PointsContext { Group, Row (ResultRow), GroupSize, StartedCount,
   FinishedCount, LeaderTime, LeaderScore, Settings, Setting<T>() }`; `AdjustContext.Group` (`string`, `init`).
3. `ApiVersion.Current = 6` + рядок `<remarks>`.

### Крок 2. Ядро: стратегія й провайдер
Файли: `BusinessLogic/Disciplines/IDisciplineStrategy.cs`, `DisciplineStrategyBase.cs`, `UnknownDisciplineStrategy.cs`,
`Plugins/PluginDisciplineStrategy.cs`, `DisciplineStrategyProvider.cs`, `DisciplineSettings.cs`.
1. `IDisciplineStrategy`: `bool AwardsOwnPoints`, `decimal? OwnPoints(PointsContext)`, `DisciplineId SettingsOwnerId`.
2. Вбудовані: `false`, `null`, `Id`.
3. `PluginDisciplineStrategy`: `AwardsOwnPoints = Guard(AwardsPoints) && Competitors == Individual`;
   `OwnPoints` → `Guard(() => _discipline.Points(ctx), () => null)`; `SettingsOwnerId` / `Settings` за замовчуванням
   власні; метод `ShareSettingsOf(PluginDisciplineStrategy owner)` підміняє їх на власника.
4. `DisciplineStrategyProvider`: після побудови всіх стратегій плагіна — для кожної з `SharesSettingsWith` знайти
   власника з тим самим `PluginId` (і без власного `SharesSettingsWith`) → `ShareSettingsOf`; інакше лог і власні.
5. `DisciplineSettings.Resolve(strategy, …)` → `Resolve(strategy.SettingsOwnerId, strategy.Settings, …)`.
6. `CompetitionEditorService.GetDisciplineSettingsAsync` / `SaveDisciplineSettingsAsync`: працювати з
   `SettingsOwnerId` (збереження під власником).

### Крок 3. Ядро: розрахунок
Файл: `BusinessLogic/Services/Results/DayResultsCalculator.cs`.
1. Етап (c) adjust: передати `Group = groupNames[link.GroupId]` в `AdjustContext` (словник `groupNames` підняти вище).
2. `AwardPoints`: прибрати `if (rules.Count == 0) return;` (перевіряти правило всередині циклу); на кожну групу —
   якщо `pointsStrategy.AwardsOwnPoints`: для кожного OK/не П/К/без `UnrankedReason` викликати `OwnPoints` з
   `PointsContext` (ті ж лічильники й лідер, що для формули; `Settings` = `SettingsOf` — передати делегат у метод) і
   записати `Points`; правило групи пропустити.
3. Тест: `tests/OrientPyx.Tests/Core/PluginDisciplineTests.cs` — тестова дисципліна в самому тестовому проєкті
   (або плагін «Пліч-о-пліч» після кроку 5): очки без правила; правило ігнорується; виняток у `Points` → очок немає +
   `PluginRuntimeErrors`; `SharesSettingsWith` (свій / чужий / невідомий id); `AdjustContext.Group` заповнений.
4. `dotnet build` + `dotnet test tests/OrientPyx.Tests.sln` (golden-знімки не мають змінитись — вбудовані дисципліни
   не зачеплено).

### Крок 4. Ядро: UI-дрібниці
1. `Presentation/ViewModels/Pages/PluginSettingsViewModel.LoadSectionsAsync`: пропускати стратегії з
   `SettingsOwnerId != Id`; «використовується в дні» для власника = він сам або будь-хто, хто ділить його налаштування.
2. `OnlineResultsViewModel.UpdatePointsRuleStatus`: група з дисципліною `AwardsOwnPoints` = має очки (немає хибного
   попередження).
3. ~~Сторінка «Групи»: вибір правила неактивний~~ — **відкладено**: `SheetColumnBuilder.Combo` не має `enabledPath`, потрібне розширення спільного контрола. Правило такої групи просто ігнорується (сторінка «Онлайн» це пояснює).
4. Нові рядки локалізації — у `uk-UA.json` і `en-US.json`.

### Крок 5. Проєкт плагіна
1. `plugins/PlichOPlich/PlichOPlich.csproj` (`<Project Sdk="Microsoft.NET.Sdk" />`), `dotnet sln plugins/OrientPyx.Plugins.sln add …`,
   `ProjectReference` у `tests/OrientPyx.Tests/OrientPyx.Tests.csproj` (як у WeightedRelay).
2. Файли: `PlichOPlichPlugin.cs` (Info, поля, дисципліни, звіти, рядки), `Rules/GroupNames.cs`, `Rules/Points.cs`,
   `Rules/Admission.cs` (дитина + команда), `Rules/TeamScoring.cs` (кращі N, нулі, 5.9, сезон),
   `Disciplines.cs`, `Reports/AdmissionReport.cs`, `Reports/StageReport.cs`, `Reports/SeasonReport.cs`, `Strings.cs`.
3. `PlichRules` без залежностей від хоста — юніт-тести на чистих даних (`tests/.../Core/PlichOPlichTests.cs`, §5).

### Крок 6. Дисципліни плагіна
`plich.set` (SetCourse, налаштування `points` + `step`, `AwardsPoints`, `Points`, `AdjustTime` → колонка «Допуск»,
`RequiredFields = ["gender", "grade"]`) і `plich.choice` (ScoreByCount, те саме + `SharesSettingsWith = "plich.set"`).
Тест через `PluginsOnAsync("plich")`: день з групами `Ч5-6`/`Ж5-6`, очки 100/95/90/85/84…, нулі після 88-го,
змінена таблиця діє на обидві дисципліни.

### Крок 7. Звіти
1. «Мандатна перевірка» (Day) — §4.1.
2. «Залік етапу» (Day) — §4.2, налаштування `Setting.Table("outOfScoring", …, колонки «Школа» | «Вікова група»,
   scope: Day)`; очки з `ReportResult.Points`, запасний розрахунок за таблицею з `ReportGroup.Settings` групи дня на
   дисципліні плагіна.
3. «Залік сезону» (Competition) — §4.3: для кожного дня той самий розрахунок етапу (спільна функція), колонка на день.
4. Тести звітів через `BuildPluginReportAsync` на тестовому змаганні: контрольні приклади чекліста, ручний «поза
   заліком», нічия 5.9, сезонна сума і нічия.

### Крок 8. Документація й перевірка
1. `website/content/plugins/api.md` — `PointsContext`, нові члени `Discipline`, `AdjustContext.Group`
   (`PluginDocsTests`); сторінка контракту дисципліни — API 6.
2. `CLAUDE.md` (рядок `ApiVersion.Current … 6 = …`) і `.claude/rules/plugins.md` (Очки дисципліни, спільні налаштування).
3. Сторінка для організаторів у `website/content/` (назви груп, колонки CSV, налаштування, звіти, обмеження).
4. `dotnet build`, `dotnet build plugins/OrientPyx.Plugins.sln`, `dotnet test tests/OrientPyx.Tests.sln`; вручну —
   змагання-сезон з двома днями, CSV-імпорт, протокол з Очками, три звіти, експорт у Word.

### Ризики
- `ParticipantView.Club` — назва клубу; різне написання шкіл у CSV дасть різні команди → у мандатному звіті
  попередження про схожі назви (`TextKey`) не робимо, покладаємось на довідник клубів.
- Учасника без групи зі строгою назвою плагін не рахує — видно в мандатному звіті.
