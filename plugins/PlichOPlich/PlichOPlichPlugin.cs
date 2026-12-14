using OrientPyx.Plugins.Sdk;
using PlichOPlich.Rules;

namespace PlichOPlich;

/// <summary>
/// «Пліч-о-пліч»: the school orienteering events of the season 2026–2027 (Додаток №9 до Регламенту). A competition
/// is the season, a day is a stage. The personal disciplines give «Очки» by place (a table edited on the plugin's
/// page); the reports check the stage applications and compute the team scoring of a stage and of the season.
/// The two-leg mixed relay is not covered.
/// </summary>
public sealed class PlichOPlichPlugin : IOrientPyxPlugin
{
    public PluginInfo Info => new("plich", "Пліч-о-пліч", "1.0", MinApiVersion: 6,
        Author: "OrientPyx",
        Description: "Шкільні змагання «Пліч-о-пліч»: очки за місця, мандатна перевірка, загальнокомандний залік етапу й сезону.");

    public void Register(IPluginBuilder p)
    {
        // Same key as «Зважена естафета»'s «Стать»: one field shared by both plugins (Р-17).
        p.AddParticipantField(Fields.Gender, "Стать", FieldKind.Choice("Ч", "Ж"), Import.Gender);
        p.AddParticipantField(Fields.Grade, "Клас", FieldKind.Number, Import.Grade);
        p.AddDiscipline<SetCourseDiscipline>();
        p.AddDiscipline<ChoiceDiscipline>();
        p.AddReport<AdmissionReport>();
        p.AddReport<StageReport>();
        p.AddReport<SeasonReport>();
        p.AddStrings("uk-UA", Strings.Uk);
        p.AddStrings("en-US", Strings.En);
    }
}

/// <summary>How a CSV application fills «Стать» and «Клас».</summary>
internal static class Import
{
    public static readonly FieldImport Gender = FieldImport.From("Стать", "Стать (Ч/Ж)", "Gender", "Sex", "Pol", "Пол")
        .Value("ч", "Ч").Value("м", "Ч").Value("ю", "Ч").Value("чол", "Ч").Value("чоловіча", "Ч").Value("чоловік", "Ч")
        .Value("учень", "Ч").Value("хлопець", "Ч").Value("хлопчик", "Ч").Value("юнак", "Ч")
        .Value("ж", "Ж").Value("д", "Ж").Value("жін", "Ж").Value("жіноча", "Ж").Value("жінка", "Ж")
        .Value("учениця", "Ж").Value("дівчина", "Ж").Value("дівчинка", "Ж").Value("дівчата", "Ж")
        .Value("M", "Ч").Value("F", "Ж").Value("male", "Ч").Value("female", "Ж")
        .Value("1", "Ч").Value("0", "Ж");

    public static readonly FieldImport Grade = FieldImport.From("Клас", "Клас навчання", "Grade", "Class");
}

internal static class Strings
{
    public static readonly IReadOnlyDictionary<string, string> Uk = new Dictionary<string, string>
    {
        ["name.set"] = "Пліч-о-пліч: заданий напрямок",
        ["name.choice"] = "Пліч-о-пліч: за вибором",
        ["column.admission"] = "Допуск",
        ["setting.points"] = "Очки за місця",
        ["setting.step"] = "Далі мінус очок за кожне місце",
        ["setting.outOfScoring"] = "Поза загальнокомандним заліком (рішення мандатної комісії)",
        ["table.school"] = "Школа (як у полі «Клуб»)",
        ["table.age"] = "Вікова група (5-9 або 9-12; порожньо — обидві)",
        ["report.admission"] = "Мандатна перевірка",
        ["report.admission.description"] = "Заявка кожної школи на етап (вибраний день): кількість у групах учасників і зауваження за пп. 1.4–1.9, 2.2–2.3. Лише попередження — вивести команду із заліку можна в таблиці «Поза загальнокомандним заліком» на сторінці плагіна.",
        ["report.onlyProblems"] = "Лише школи й учасники із зауваженнями",
        ["report.noRemarks"] = "без зауважень",
        ["report.outOfScoring"] = "поза заліком (рішення комісії)",
        ["report.allGood"] = "Зауважень немає.",
        ["report.notes"] = "Примітки",
        ["report.count"] = "{0}: {1} (Ж {2})",
        ["report.stage.name"] = "Загальнокомандний залік етапу",
        ["report.stage.description"] = "Етап — вибраний день. У кожній дисципліні зараховуються кращі особисті результати школи незалежно від протоколу (6 — для 5-9 класів, 4 — для 9-12), порожня позиція — 0 очок; рівність — за кількістю перших, других… місць (п. 5.9).",
        ["report.season"] = "Загальнокомандний залік сезону",
        ["report.season.description"] = "Сума заліку етапів (днів змагання) по кожній школі; етап, на якому команда була поза заліком, — 0. Рівність — за кількістю перших, других… командних місць на етапах.",
        ["report.stage"] = "Етап {0}",
        ["report.ageGroup"] = "{0} класи",
        ["report.counted"] = "Зараховується {0} кращих результатів у кожній дисципліні",
        ["report.outShort"] = "п/з",
        ["report.outNote"] = "п/з — поза загальнокомандним заліком (рішення мандатної комісії), без місця.",
        ["report.season.outNote"] = "п/з — етап, на якому команда була поза заліком; у суму не входить.",
        ["report.noSchool"] = "(школу не вказано)",
        ["report.builtin.set"] = "заданий напрямок",
        ["report.builtin.choice"] = "за вибором",
        ["report.unknownExclusions"] = "У таблиці «Поза загальнокомандним заліком» є школи без команди в цей день: {0}.",
        ["report.otherGroups"] = "Учасники в групах, що не є групами «Пліч-о-пліч» (не враховані): {0}.",
        ["report.col.place"] = "Місце",
        ["report.col.school"] = "Школа",
        ["report.col.schoolOrChild"] = "Школа / учасник",
        ["report.col.group"] = "Група",
        ["report.col.gender"] = "Стать",
        ["report.col.grade"] = "Клас",
        ["report.col.remarks"] = "Зауваження",
        ["report.col.protocolPlace"] = "Місце в протоколі",
        ["report.col.points"] = "Очки",
        ["report.col.total"] = "Разом",
        ["table.place"] = "Місце",
        ["table.points"] = "Очки",
        ["issue.unknownGroup"] = "група «{0}» не є групою «Пліч-о-пліч» (Ч5-6 … Ж11-12)",
        ["issue.noGender"] = "не вказано стать",
        ["issue.boyInGirls"] = "учень у протоколі учениць",
        ["issue.noGrade"] = "не вказано клас",
        ["issue.gradeTooLow"] = "{0} клас — молодші за 5 клас не допускаються",
        ["issue.gradeNotForGroup"] = "{0} клас не допускається до групи {1}",
        ["issue.noSection"] = "немає жодного учасника в групі {0}",
        ["issue.fewInSection"] = "у групі {0} лише {1} особа (потрібно щонайменше 2)",
        ["issue.manyInSection"] = "у групі {0} {1} осіб (не більше 4)",
        ["issue.noGirl"] = "у групі {0} немає учениці",
        ["issue.noBoy"] = "у команді немає жодного учня",
        ["issue.tooMany"] = "у заявці {0} осіб (не більше {1})",
        ["issue.many78"] = "учнів 7–8 класів {0} (не більше 4)",
    };

    public static readonly IReadOnlyDictionary<string, string> En = new Dictionary<string, string>
    {
        ["name.set"] = "Пліч-о-пліч: set course",
        ["name.choice"] = "Пліч-о-пліч: score by count",
        ["column.admission"] = "Admission",
        ["setting.points"] = "Points by place",
        ["setting.step"] = "Then minus points per place",
        ["setting.outOfScoring"] = "Out of the team scoring (mandate commission's decision)",
        ["table.school"] = "School (as in the «Club» field)",
        ["table.age"] = "Age group (5-9 or 9-12; blank — both)",
        ["report.admission"] = "Mandate check",
        ["report.admission.description"] = "Each school's application for the stage (the picked day): head-counts per group and the remarks of §§ 1.4–1.9, 2.2–2.3. Warnings only — take a team out of the scoring in the «Out of the team scoring» table on the plugin's page.",
        ["report.onlyProblems"] = "Only schools and runners with remarks",
        ["report.noRemarks"] = "no remarks",
        ["report.outOfScoring"] = "out of the scoring (commission's decision)",
        ["report.allGood"] = "No remarks.",
        ["report.notes"] = "Notes",
        ["report.count"] = "{0}: {1} (F {2})",
        ["report.stage.name"] = "Stage team scoring",
        ["report.stage.description"] = "The stage is the picked day. In each discipline the school's best personal results count regardless of the protocol (6 for grades 5-9, 4 for 9-12); an empty position is 0; a tie — by the number of first, second… places (§ 5.9).",
        ["report.season"] = "Season team scoring",
        ["report.season.description"] = "The sum of the stage (day) scoring per school; a stage where the team was out of the scoring counts 0. A tie — by the number of first, second… team places at the stages.",
        ["report.stage"] = "Stage {0}",
        ["report.ageGroup"] = "Grades {0}",
        ["report.counted"] = "The best {0} results count in each discipline",
        ["report.outShort"] = "o/s",
        ["report.outNote"] = "o/s — out of the team scoring (mandate commission's decision), no place.",
        ["report.season.outNote"] = "o/s — a stage where the team was out of the scoring; not in the sum.",
        ["report.noSchool"] = "(no school)",
        ["report.builtin.set"] = "set course",
        ["report.builtin.choice"] = "score by count",
        ["report.unknownExclusions"] = "The «Out of the team scoring» table lists schools with no team on this day: {0}.",
        ["report.otherGroups"] = "Runners in groups that are not «Пліч-о-пліч» groups (not counted): {0}.",
        ["report.col.place"] = "Place",
        ["report.col.school"] = "School",
        ["report.col.schoolOrChild"] = "School / runner",
        ["report.col.group"] = "Group",
        ["report.col.gender"] = "Gender",
        ["report.col.grade"] = "Grade",
        ["report.col.remarks"] = "Remarks",
        ["report.col.protocolPlace"] = "Protocol place",
        ["report.col.points"] = "Points",
        ["report.col.total"] = "Total",
        ["table.place"] = "Place",
        ["table.points"] = "Points",
        ["issue.unknownGroup"] = "group «{0}» is not a «Пліч-о-пліч» group (Ч5-6 … Ж11-12)",
        ["issue.noGender"] = "no gender",
        ["issue.boyInGirls"] = "a boy in the girls' protocol",
        ["issue.noGrade"] = "no grade",
        ["issue.gradeTooLow"] = "grade {0} — below grade 5 is not admitted",
        ["issue.gradeNotForGroup"] = "grade {0} is not admitted to group {1}",
        ["issue.noSection"] = "nobody in group {0}",
        ["issue.fewInSection"] = "only {1} in group {0} (at least 2 needed)",
        ["issue.manyInSection"] = "{1} in group {0} (at most 4)",
        ["issue.noGirl"] = "no girl in group {0}",
        ["issue.noBoy"] = "no boy in the team",
        ["issue.tooMany"] = "{0} in the application (at most {1})",
        ["issue.many78"] = "{0} pupils of grades 7–8 (at most 4)",
    };
}
