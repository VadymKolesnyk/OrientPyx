# Розбір стандартних плагінів

Плагін «Зважена естафета», що входить у кожну інсталяцію OrientPyx, — це й добрий приклад: короткий, але
справжній. Тут розібрано його код. Як користуватися плагіном на змаганнях — у розділі [Стандартні плагіни](../guides/standard-plugins.md).

Повний код лежить у репозиторії:

- [`plugins/WeightedRelay/WeightedRelayPlugin.cs`](https://github.com/VadymKolesnyk/OrientPyx/blob/main/plugins/WeightedRelay/WeightedRelayPlugin.cs)

Другий стандартний плагін, «Пліч-о-пліч», тут не розібрано, але його код теж відкритий:
[`plugins/PlichOPlich`](https://github.com/VadymKolesnyk/OrientPyx/tree/main/plugins/PlichOPlich). Це приклад власних
«Очок» виду змагань і командного заліку у звіті.

Нижче код «Зваженої естафети» наведено з україномовними коментарями; логіка — та сама, що в репозиторії.

## «Зважена естафета»

**Що робить.** Естафета, у якій час кожного етапу множиться на коефіцієнт K учасника за віком і статтю; час
команди — сума зважених часів етапів. Таблиця коефіцієнтів одна на все змагання.

**Чого навчитися:** додаткове поле учасника зі списком і його імпорт з файлів; табличне налаштування на все змагання;
`RangeTable` і `Age`; `MarkUnranked`; червона клітинка; естафета як основа; звіт із результатів дня.

### Поле «Стать»

```csharp
public sealed class WeightedRelayPlugin : IOrientPyxPlugin
{
    public PluginInfo Info => new("weighted", "Зважена естафета", "1.6", MinApiVersion: 4,
        Author: "OrientPyx", Description: "Час етапу × коефіцієнт за віком і статтю; час команди = Σ T·K.");

    public void Register(IPluginBuilder p)
    {
        p.AddParticipantField("gender", "Стать", FieldKind.Choice("Ч", "Ж"), Gender.Import);
        p.AddDiscipline<WeightedRelayDiscipline>();
        p.AddReport<CheckReport>();
        p.AddStrings("uk-UA", Strings.Uk);
        p.AddStrings("en-US", Strings.En);
    }
}

internal static class Gender
{
    public const string Male = "Ч";
    public const string Female = "Ж";

    // UOF <Pol>: 1 = чоловік, 0 = жінка; IOF <Person sex="M|F">; колонка «Стать» / «Gender» у CSV.
    public static readonly FieldImport Import = FieldImport.From("Pol", "Стать", "sex", "Gender", "Пол")
        .Value("1", Male).Value("0", Female)
        .Value("M", Male).Value("F", Female)
        .Value("male", Male).Value("female", Female)
        .Value("чол", Male).Value("жін", Female)
        .Value("чоловік", Male).Value("жінка", Female);
}
```

Ключ `gender` належить колонці «Стать», яка є в програмі завжди: окремого поля плагіна не створюється, плагін читає
цю колонку (`Participant.Field("gender")` — «Ч», «Ж» або `null`). Вона й так імпортується з UOF `<Pol>` (`1`/`0`) та
IOF `sex` (`M`/`F`), а назви й переклади з `FieldImport` плагіна додаються до її власних, поки плагін увімкнено
(«Пліч-о-пліч» так навчає її шкільних слів: «учениця» → «Ж»). Будь-яке інше поле з `FieldImport` з'явиться в
змаганні, щойно вид змагань плагіна виберуть на сторінці «Дні» чи «Групи» — або раніше, коли імпорт учасників принесе
значення; переклад діє лише під час імпорту. Підпис поля — звичайний текст, він не перекладається. `MinApiVersion: 4` — бо `FieldImport` і звіти з'явилися в API 2,
налаштування виду змагань у звіті (колонка «K» у «Перевірці K») — в API 3, а колонка поза онлайн-результатами
(`Online = false` в «T·K») — в API 4.

### Вид змагань

```csharp
public sealed class WeightedRelayDiscipline : Discipline
{
    public override string Id => "weighted.relay";
    public override string Name => "name.relay";
    public override BuiltinDiscipline BasedOn => BuiltinDiscipline.Relay;

    public override bool AwardsRanks => false;

    public override IEnumerable<string> RequiredFields => ["gender"];

    public override IEnumerable<SettingDef> Settings =>
        [Setting.Table("k", "setting.k", Coefficients.Columns, Coefficients.Default, scope: SettingScope.Competition)];

    public override IEnumerable<ResultColumnDef> Columns =>
    [
        Column.Time("time", "column.time", r => r.Get<TimeSpan?>("time")),   // чистий час етапу T
        Column.Number("k", "column.k", r => r.Get<double?>("k"), format: Coefficients.Format,
            problem: r => r.Get<bool>(MissingKey)),          // червона, коли K не визначено
        Column.Time("adj", "column.adj", r => r.Get<TimeSpan?>("adj")) with { Online = false },
    ];

    private const string MissingKey = "k.missing";
```

- Основа — «Естафета»: команди, етапи, передача, перезапуски, дистанції етапів, місця команд — усе вбудоване.
  Плагін змінює лише час етапу.
- `RequiredFields` — порожня «Стать» червоніє в таблицях учасників у тих, хто біжить у групі «Зваженої естафети»;
  на результати підсвітка не впливає. Саме поле створюється завдяки `AddParticipantField`.
- Таблиця K має область `SettingScope.Competition`: одна на всі дні й групи з цим видом змагань.
- Колонки «Час», «K» і «T·K» — у такому порядку вони стоять у таблиці дня й у протоколі. «Час» — чистий час етапу:
  у колонці «Результат» уже T·K.
- `with { Online = false }` — «T·K» не публікується онлайн: на сайті «Результат» етапу і є T·K, окрема колонка
  лише повторювала б його. Онлайн лишаються «Час», «K» і «Результат».
- Колонка «K» з форматом `"0.000"` (`Coefficients.Format`) і `problem` — клітинка червона, коли коефіцієнт визначити не вдалося.

### Таблиця коефіцієнтів

```csharp
internal static class Coefficients
{
    public static readonly IReadOnlyList<TableColumnDef> Columns =
    [
        TableColumnDef.Text("range", "table.age"),
        TableColumnDef.Number("Ч", "table.male"),
        TableColumnDef.Number("Ж", "table.female"),
    ];

    public static readonly TableValue Default = TableValue.FromRows(Columns,
        ["0–15", "0.950", "0.850"],
        ["16–17", "0.990", "0.870"],
        // … ще 10 рядків …
        ["80+", "0.505", "0.395"]);

    public const string Format = "0.000";   // K з трьома знаками, як у таблиці (0.975, 0.755)

    // K учасника: вік у рік дня × стать; поза таблицею — найближчий рядок. null — немає року чи статі
    // (або K для них).
    public static double? Of(TableValue? table, ParticipantView participant, DateOnly date) =>
        participant.BirthYear is { } year && participant.Field("gender") is { } gender
            ? RangeTable.FromSetting(table).Lookup(Age.InYear(year, date), gender)
            : null;

    // K так, як його показує колонка «K», — для звіту.
    public static string? Text(TableValue? table, ParticipantView participant, DateOnly date) =>
        Of(table, participant, date)?.ToString(Format, CultureInfo.InvariantCulture);
}
```

Ключі колонок «Ч» і «Ж» дорівнюють значенням поля «Стать» — тож значення поля можна прямо передати в
`RangeTable.Lookup` як ключ колонки. Колонка `"range"` — діапазон віку; `RangeTable.FromSetting` читає її за
замовчуванням. `TableValue.FromRows` будує значення за замовчуванням з позиційних рядків; кнопка «Скинути до
типової» в редакторі таблиці повертає саме його. `Of` шукає K учасника — ним користуються і вид змагань, і звіт (звіт — через `Text`: число `double` звіт друкує з
двома знаками, а K має три).

### Коефіцієнт для етапу

```csharp
    public override TimeSpan AdjustTime(AdjustContext ctx)
    {
        ctx.Row.Set("time", ctx.Time);   // «Час» — і тоді, коли K не визначено

        if (Coefficients.Of(ctx.Setting<TableValue>("k"), ctx.Participant, ctx.Date) is not { } coefficient)
        {
            // Немає року народження чи статі (або K для них): команда без місця й очок,
            // етап рахується з K = 1.
            ctx.Row.Set(MissingKey, true);
            ctx.Row.MarkUnranked(MissingKey);
            return ctx.Time;
        }

        // T·K — з повною точністю, як будь-який час; частки секунди програма відкине лише при показі,
        // тож при K = 1 «T·K» = «Час».
        var adj = ctx.Time * coefficient;
        ctx.Row.Set("k", coefficient);
        ctx.Row.Set("adj", adj);
        return adj;
    }

}
```

- `AdjustTime` викликається для кожного OK-етапу; `ctx.Time` — час етапу, `ctx.Leg` — номер етапу.
- Вік — `Age.InYear(рік народження, ctx.Date)`: рік дня змагань мінус рік народження. Якщо дату дня не задано,
  програма бере дату найранішого фінішу дня.
- `RangeTable.Lookup`: вік, менший за перший діапазон, бере перший рядок; більший за останній — останній
  («80+»); у проміжку між рядками — найближчий.
- `MarkUnranked(MissingKey)` на етапі знімає з місця й очок **усю команду**, але її час рахується й показується.
  Причина — ключ рядків: у протоколі після прізвища друкується «K не визначено». Щойно організатор заповнить
  дату народження чи стать, результати перераховуються й команда отримує місце.
- Програма складає скориговані часи етапів у час команди й ставить місця вбудованим правилом естафети — разом із
  правилами для перезапусків. `Rank` плагін не перевизначає.

### Звіт «Перевірка K»

```csharp
public sealed class CheckReport : Report
{
    public override string Id => "weighted.check";
    public override string Name => "report.check";
    public override string Description => "report.check.description";

    public override IEnumerable<SettingDef> Settings =>
        [Setting.Bool("onlyProblems", "report.onlyProblems", defaultValue: true, scope: SettingScope.Competition)];

    public override ReportDocument Build(ReportContext ctx)
    {
        var onlyProblems = ctx.Setting<bool>("onlyProblems");
        var date = ctx.Day?.Date ?? DateOnly.FromDateTime(DateTime.Today);
        var sections = new List<ReportSection>();
        foreach (var group in ctx.Day?.Groups ?? [])
        {
            if (!group.Discipline.StartsWith("weighted.", StringComparison.Ordinal))
                continue;

            var table = group.Setting<TableValue>("k");   // таблиця K змагання (API 3)
            var rows = new List<ReportRow>();
            foreach (var team in group.Teams)
            {
                var legs = team.Legs.Select((runner, i) => (Leg: i + 1, Runner: runner, Problem: Problem(ctx, runner))).ToList();
                if (onlyProblems && legs.All(l => l.Problem is null))
                    continue;
                rows.Add(ReportRow.Caption(team.Number > 0 ? team.Number : null, team.Name, null, null, null, null));
                foreach (var (leg, runner, problem) in legs)
                    rows.Add(ReportRow.Sub(leg, runner?.Participant.FullName ?? ctx.Text("report.noRunner"),
                        runner?.Participant.BirthYear, runner?.Participant.Field("gender"),
                        runner is null ? null : Coefficients.Text(table, runner.Participant, date), problem));
            }
            if (rows.Count > 0)
                sections.Add(new ReportSection { Title = group.Name, Rows = rows });
        }

        return new ReportDocument
        {
            Subtitle = sections.Count == 0 ? ctx.Text("report.allGood") : string.Empty,
            Officials = false,
            Columns =
            [
                new ReportColumn("report.col.number"),
                new ReportColumn("report.col.name") { Wrap = true },
                new ReportColumn("report.col.year"),
                new ReportColumn("report.col.gender"),
                new ReportColumn("column.k"),
                new ReportColumn("report.col.problem") { Wrap = true },
            ],
            Sections = sections,
        };
    }
    // Problem(ctx, runner) — «немає року народження», «не вказано стать», «стать «M» — має бути «Ч» або «Ж»» або null.
}
```

Що тут відбувається:

- `AddReport<CheckReport>()` — і в меню «Плагіни» пункт «Зважена естафета» стає підменю: «Налаштування…» і
  «Перевірка K». Сторінку звіту, вибір дня, експорт у Word і шапку документа дає програма.
- `ctx.Day.Groups` — групи вибраного дня з уже порахованими результатами; `group.Teams` — команди естафети з
  учасниками за етапами (`null` — етап нікому не призначено).
- `group.Setting<TableValue>("k")` — таблиця коефіцієнтів, збережена для змагання (без неї — типова): та сама, з
  якої рахує `AdjustTime`. Тож колонка «K» показує коефіцієнт кожного учасника ще до старту, коли результатів
  немає, і порожня там, де K не визначиться.
- `ReportRow.Caption` — жирний рядок команди, `ReportRow.Sub` — рядки учасників під нею з відступом. `null` у
  клітинці — порожньо, рік друкується як є, дробове число — з двома знаками («0.98»).
- Текст, який звіт кладе в клітинки, програма не перекладає — тому `ctx.Text("report.noRunner")`. Підписи колонок
  (`ReportColumn`) — ключі рядків плагіна, їх програма перекладає сама.
- Налаштування звіту — ті самі `Setting.*`; «Лише команди з проблемами» з `SettingScope.Competition` одне на все
  змагання.

## Що з цього взяти у свій плагін

- Починайте з `base.…` і змінюйте відповідь основи, а не пишіть перевірку з нуля.
- Усе, що треба показати в колонці, кладіть у `ctx.Row.Set` — колонка бачить лише ці значення.
- Числа, які можуть відрізнятися на різних змаганнях, виносьте в налаштування; одну таблицю на все змагання —
  в налаштування з `SettingScope.Competition`.
- Учасник без потрібних даних — це `MarkUnranked` з поясненням, а не виняток.
- Ідентифікатори плагіна, видів змагань, звітів, ключі налаштувань і колонок вибирайте один раз і назавжди.
- Дані, які плагіну потрібні від учасника, оголошуйте з `FieldImport` — тоді їх принесе імпорт, і нікому не
  доведеться заповнювати поле вручну.
- Те, що треба побачити чи роздрукувати (залік, перевірка), — це звіт: плагін лише складає рядки.
