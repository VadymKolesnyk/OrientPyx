using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.Operations;
using OrientPyx.DataAccess.Documents;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The CSV / Excel participant import's guesses: whether the first row is a header (<see cref="CsvHeaderDetector"/>),
/// which field a column holds by its values (<see cref="CsvContentGuesser"/>) on realistic Ukrainian registration tables,
/// a separate first-name column, the parsers' table shape, and the mapping window's view model — the 20-row preview,
/// the header switch re-mapping, a manual choice surviving it and the preview's own dropdowns.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class CsvImportGuessTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    // A fixed year so birth years judge the same on any date.
    private const int Year = 2026;

    private static readonly string[] Surnames =
        ["Коваль", "Бондар", "Шевченко", "Мельник", "Ткаченко", "Кравченко", "Олійник", "Лисенко", "Руденко", "Савченко", "Петренко", "Гнатюк"];

    private static readonly string[] FirstNames = ["Олег", "Ірина", "Андрій", "Софія", "Максим", "Анна", "Денис"];
    private static readonly string[] Groups = ["Ч18", "Ж16", "Ч21", "Ж14", "Ч40", "Ж18", "Ч21", "Ж12"];
    private static readonly string[] Clubs = ["Азимут", "Орієнтир", "Полісся", "Вертикаль"];
    private static readonly string[] Regions = ["Київська", "Львівська", "Житомирська", "Харківська", "Київська"];
    private static readonly string[] Ranks = ["КМСУ", "I", "МСУ", "II", "", "III", "I-ю", "б/р"];
    private static readonly string[] Payments = ["350", "300", "400", "250"];

    // A headerless registration export: ПІБ, рік, група, клуб, регіон, чіп, номер, розряд, стать, оплата.
    private static List<IReadOnlyList<string>> Registration(int count) =>
        Enumerable.Range(0, count).Select(i => (IReadOnlyList<string>)
        [
            Surnames[i % Surnames.Length] + " " + FirstNames[i % FirstNames.Length],
            (1975 + i * 7 % 38).ToString(),
            Groups[i % Groups.Length],
            Clubs[i % Clubs.Length],
            Regions[i % Regions.Length],
            (8001000 + i * 13).ToString(),
            (101 + i).ToString(),
            Ranks[i % Ranks.Length],
            Groups[i % Groups.Length][..1],
            Payments[i % Payments.Length],
        ]).ToList();

    private static readonly ImportField Sex = new(CustomField.Sex, CustomField.SystemImport(CustomField.SexKey), null, true);

    private static IReadOnlyList<ImportTarget> AllTargets(params ImportField[] fields) =>
        [.. ImportTarget.Builtins, .. fields.Select(f => ImportTarget.Field(f.Key))];

    // ── Header detection ──

    [Fact]
    public void Header_UkrainianCaptions_AreAHeader()
    {
        var rows = Registration(6);
        Assert.True(CsvHeaderDetector.HasHeader(
            ["Прізвище, ім'я", "Рік народження", "Група", "Клуб", "Регіон", "Чіп", "Номер", "Розряд", "Стать", "Оплата"], rows, [Sex]));
        // Unknown words over numbers still read as captions («Рік» over years, «Картка» over chip numbers).
        Assert.True(CsvHeaderDetector.HasHeader(["Учасник", "Рік", "Картка"],
            [["Коваль Олег", "2008", "8001234"], ["Бондар Ірина", "2010", "8001235"]]));
        // English captions.
        Assert.True(CsvHeaderDetector.HasHeader(["Bib", "Name", "YOB", "Class", "Club"],
            [["1", "Ivan Koval", "2008", "M18", "Azimut"], ["2", "Iryna Bondar", "2010", "W16", "Azimut"]]));
    }

    [Fact]
    public void Header_DataRow_IsNotAHeader()
    {
        var rows = Registration(13);
        Assert.False(CsvHeaderDetector.HasHeader(rows[0], rows.Skip(1).ToList(), [Sex]));
        // Text only: the first row's club and group recur below — a participant, not captions.
        Assert.False(CsvHeaderDetector.HasHeader(["Коваль Олег", "Ч18", "Азимут"],
            [["Бондар Ірина", "Ж16", "Орієнтир"], ["Шевченко Андрій", "Ч18", "Азимут"], ["Мельник Софія", "Ж14", "Орієнтир"]]));
        // Words that are hints inside data cells («Київська область», «Клуб …») do not make a header when the column
        // below says the same.
        Assert.False(CsvHeaderDetector.HasHeader(["Коваль Олег", "Київська область", "2008"],
            [["Бондар Ірина", "Львівська область", "2010"], ["Шевченко Андрій", "Київська область", "1995"]]));
    }

    [Fact]
    public void Header_EdgeCases()
    {
        // Nothing to go by (unknown words over text, nothing repeats): the usual layout — a header.
        Assert.True(CsvHeaderDetector.HasHeader(["Хто", "Звідки"], [["Коваль Олег", "Азимут"], ["Бондар Ірина", "Орієнтир"]]));
        // One row: a header only when it names a field.
        Assert.True(CsvHeaderDetector.HasHeader(["ПІБ", "Група"], []));
        Assert.False(CsvHeaderDetector.HasHeader(["Коваль Олег", "Ч18"], []));
        // Two equal cells in the first row: captions differ, data may repeat.
        Assert.False(CsvHeaderDetector.HasHeader(["Ч18", "Коваль", "Ч18"], [["Ж16", "Бондар", "Ж16"], ["Ч21", "Мельник", "Ч21"]]));
        // An empty column and blank captions do not break it.
        Assert.True(CsvHeaderDetector.HasHeader(["ПІБ", "", "Рік"], [["Коваль Олег", "", "2008"]]));
    }

    // ── Content guesses ──

    [Fact]
    public void Content_HeaderlessRegistration_MapsEveryColumn()
    {
        var map = CsvContentGuesser.Guess(Registration(12), 10, AllTargets(Sex), [Sex], currentYear: Year);
        Assert.Equal(0, map[ImportTarget.FullName]);
        Assert.Equal(1, map[ImportTarget.BirthDate]);
        Assert.Equal(2, map[ImportTarget.Group]);
        Assert.Equal(3, map[ImportTarget.Club]);
        Assert.Equal(4, map[ImportTarget.Region]);
        Assert.Equal(5, map[ImportTarget.Chip]);
        Assert.Equal(6, map[ImportTarget.Number]);
        Assert.Equal(7, map[ImportTarget.Rank]);
        Assert.Equal(8, map[ImportTarget.Field(CustomField.SexKey)]);
        Assert.Equal(9, map[ImportTarget.Payment]);
        Assert.False(map.ContainsKey(ImportTarget.FsouCode));
        Assert.Equal(map.Count, map.Values.Distinct().Count()); // a column feeds one target
    }

    [Fact]
    public void Content_SeparateSurnameAndFirstName_PatronymicLeftAlone()
    {
        string[][] rows =
        [
            ["Коваль", "Олег", "Петрович", "01.03.2008", "Ч18", "Азимут"],
            ["Бондар", "Ірина", "Іванівна", "15.07.2010", "Ж16", "Орієнтир"],
            ["Шевченко", "Андрій", "Олегович", "23.11.1995", "Ч21", "Азимут"],
            ["Мельник", "Софія", "Андріївна", "02.02.2012", "Ж14", "Полісся"],
            ["Ткаченко", "Максим", "Сергійович", "30.09.1987", "Ч40", "Орієнтир"],
            ["Кравченко", "Анна", "Петрівна", "11.04.2009", "Ж18", "Азимут"],
            ["Олійник", "Олег", "Іванович", "19.12.2001", "Ч21", "Полісся"],
            ["Лисенко", "Анна", "Олегівна", "07.06.2011", "Ж14", "Азимут"],
        ];
        var map = CsvContentGuesser.Guess(rows, 6, AllTargets(), currentYear: Year);
        Assert.Equal(0, map[ImportTarget.FullName]);
        Assert.Equal(1, map[ImportTarget.FirstName]);
        Assert.DoesNotContain(2, map.Values);
        Assert.Equal(3, map[ImportTarget.BirthDate]);
        Assert.Equal(4, map[ImportTarget.Group]);
        Assert.Equal(5, map[ImportTarget.Club]);

        // The import joins them: «Коваль» + «Олег» → «Коваль Олег».
        var data = CsvParticipantMapper.BuildData(new CsvParticipantData { Header = ["a", "b", "c", "d", "e", "f"], Rows = rows },
            map, [new EventDay { Number = 1 }]);
        Assert.Equal("Коваль Олег", data.Participants[0].FullName);
        Assert.Equal(new DateTimeOffset(2008, 3, 1, 0, 0, 0, TimeSpan.Zero), data.Participants[0].BirthDate);
    }

    [Fact]
    public void Content_AmbiguousNumberColumns()
    {
        // Bibs 1…10, FSOU codes (five digits, some with a leading zero), 7-digit chips with «0» for a runner without
        // one, birth years, and the name.
        var rows = Enumerable.Range(0, 10).Select(i => (IReadOnlyList<string>)
        [
            (i + 1).ToString(),
            (i % 2 == 0 ? "0" : "1") + (1234 + i * 377).ToString(),
            i == 3 ? "0" : (8031245 + i * 1031).ToString(),
            (1980 + i * 3 % 25).ToString(),
            Surnames[i] + " " + FirstNames[i % FirstNames.Length],
        ]).ToList();
        var map = CsvContentGuesser.Guess(rows, 5, AllTargets(), currentYear: Year);
        Assert.Equal(0, map[ImportTarget.Number]);
        Assert.Equal(1, map[ImportTarget.FsouCode]);
        Assert.Equal(2, map[ImportTarget.Chip]);
        Assert.Equal(3, map[ImportTarget.BirthDate]);
        Assert.Equal(4, map[ImportTarget.FullName]);

        // Without the bib column the years stay birth years (they repeat, they do not run 1…N).
        var noBib = rows.Select(r => (IReadOnlyList<string>)r.Skip(1).ToList()).ToList();
        var map2 = CsvContentGuesser.Guess(noBib, 4, AllTargets(), currentYear: Year);
        Assert.Equal(2, map2[ImportTarget.BirthDate]);
        Assert.False(map2.ContainsKey(ImportTarget.Number));
    }

    [Fact]
    public void Content_FiveDigitColumns_ZeroDecidesChipOrFsouCode()
    {
        // A column of five digits everywhere and no «0» is FSOU codes; with a «0» (no chip) it is SI-Card 5 chips.
        var rows = Enumerable.Range(0, 10).Select(i => (IReadOnlyList<string>)
        [
            Surnames[i] + " " + FirstNames[i % FirstNames.Length],
            (31245 + i * 1031).ToString(),
            i % 4 == 1 ? "0" : (40512 + i * 977).ToString(),
        ]).ToList();
        var map = CsvContentGuesser.Guess(rows, 3, AllTargets(), currentYear: Year);
        Assert.Equal(1, map[ImportTarget.FsouCode]);
        Assert.Equal(2, map[ImportTarget.Chip]);

        // The order of the columns does not matter.
        var swapped = rows.Select(r => (IReadOnlyList<string>)[r[0], r[2], r[1]]).ToList();
        var map2 = CsvContentGuesser.Guess(swapped, 3, AllTargets(), currentYear: Year);
        Assert.Equal(2, map2[ImportTarget.FsouCode]);
        Assert.Equal(1, map2[ImportTarget.Chip]);

        // Alone: five digits with no «0» are never chips, with a «0» never codes.
        var codesOnly = rows.Select(r => (IReadOnlyList<string>)[r[0], r[1]]).ToList();
        var map3 = CsvContentGuesser.Guess(codesOnly, 2, AllTargets(), currentYear: Year);
        Assert.Equal(1, map3[ImportTarget.FsouCode]);
        Assert.False(map3.ContainsKey(ImportTarget.Chip));
        var chipsOnly = rows.Select(r => (IReadOnlyList<string>)[r[0], r[2]]).ToList();
        var map4 = CsvContentGuesser.Guess(chipsOnly, 2, AllTargets(), currentYear: Year);
        Assert.Equal(1, map4[ImportTarget.Chip]);
        Assert.False(map4.ContainsKey(ImportTarget.FsouCode));
    }

    [Fact]
    public void Content_SportsSchoolText_IsDussh()
    {
        string[][] rows =
        [
            ["Коваль Олег", "Азимут", "КДЮСШ «Олімп»"],
            ["Бондар Ірина", "Азимут", "ДЮСШ №3 м. Київ"],
            ["Шевченко Андрій", "Полісся", ""],
            ["Мельник Софія", "Полісся", "СДЮСШОР м. Львів"],
            ["Ткаченко Денис", "Азимут", "кдюсш «Олімп»"],
            ["Кравченко Анна", "Полісся", "ДЮСШ №3 м. Київ"],
        ];
        var map = CsvContentGuesser.Guess(rows, 3, AllTargets(), currentYear: Year);
        Assert.Equal(0, map[ImportTarget.FullName]);
        Assert.Equal(1, map[ImportTarget.Club]);
        Assert.Equal(2, map[ImportTarget.Dussh]);

        // One school among clubs is no school column.
        string[][] clubs = [.. rows.Select(r => new[] { r[0], r[0] == "Коваль Олег" ? "ДЮСШ №3" : r[1] })];
        Assert.False(CsvContentGuesser.Guess(clubs, 2, AllTargets(), currentYear: Year).ContainsKey(ImportTarget.Dussh));
    }

    [Fact]
    public void Content_EmptyAndZeroColumns_KnownNamesAndTakenColumns()
    {
        string[][] rows =
        [
            ["Коваль Олег", "", "М21", "0", "Спартак"],
            ["Бондар Ірина", "", "Відкрита", "8001235", "Спартак"],
            ["Шевченко Андрій", "", "W21", "8001236", "Дніпро-О"],
            ["Мельник Софія", "", "Відкрита", "0", "Спартак"],
        ];
        // The competition's own names win, compared as they look (Cyrillic «М21» = Latin «M21»).
        var context = new ImportGuessContext(["M21", "W21", "Відкрита"], ["Спартак", "Дніпро-О"], []);
        var map = CsvContentGuesser.Guess(rows, 5, AllTargets(), context: context, currentYear: Year);
        Assert.Equal(0, map[ImportTarget.FullName]);
        Assert.DoesNotContain(1, map.Values);          // an empty column is nobody's
        Assert.Equal(2, map[ImportTarget.Group]);
        Assert.Equal(3, map[ImportTarget.Chip]);       // «0» = no chip, not a value
        Assert.Equal(4, map[ImportTarget.Club]);

        // A taken column (a header match, the user's pick) is never guessed, and a taken target is not offered.
        var free = CsvContentGuesser.Guess(rows, 5, AllTargets().Where(t => t != ImportTarget.Club), context: context,
            takenColumns: [0], currentYear: Year);
        Assert.False(free.ContainsKey(ImportTarget.FullName));
        Assert.False(free.ContainsKey(ImportTarget.Club));
    }

    [Fact]
    public void Content_PhoneAndEmail_GoToFieldsNamedSo()
    {
        var phone = new ImportField(new CustomField("telefon", "Телефон", CustomFieldKind.Text, [], CustomField.UserSource, 0), null, null, true);
        var mail = new ImportField(new CustomField("e-mail", "E-mail", CustomFieldKind.Text, [], CustomField.UserSource, 1), null, null, true);
        var other = new ImportField(new CustomField("prymitka", "Примітка", CustomFieldKind.Text, [], CustomField.UserSource, 2), null, null, true);
        string[][] rows =
        [
            ["Коваль Олег", "+380 67 123 45 67", "oleh.koval@example.com"],
            ["Бондар Ірина", "067-765-43-21", "iryna@example.org"],
            ["Шевченко Андрій", "(050) 111 22 33", "a.shevchenko@example.com"],
        ];
        var map = CsvContentGuesser.Guess(rows, 3, AllTargets(phone, mail, other), [phone, mail, other], currentYear: Year);
        Assert.Equal(1, map[ImportTarget.Field("telefon")]);
        Assert.Equal(2, map[ImportTarget.Field("e-mail")]);
        Assert.False(map.ContainsKey(ImportTarget.Field("prymitka")));
    }

    // ── First name, parsers ──

    [Fact]
    public void FirstNameColumn_ByHeader()
    {
        // «Ім'я» before «Прізвище»: the surname column is the full name, «Ім'я» the first name.
        var map = CsvParticipantMapper.AutoMap(["Ім'я", "Прізвище", "Група"], [], null, false);
        Assert.Equal(1, map[ImportTarget.FullName]);
        Assert.Equal(0, map[ImportTarget.FirstName]);
        // A lone «Ім'я» column holds the whole name.
        var lone = CsvParticipantMapper.AutoMap(["Ім'я", "Група"], [], null, false);
        Assert.Equal(0, lone[ImportTarget.FullName]);
        Assert.False(lone.ContainsKey(ImportTarget.FirstName));
        // «Прізвище, ім'я» is the full name, never the first name.
        Assert.False(CsvParticipantMapper.IsFirstNameCaption("Прізвище, ім'я"));
        Assert.True(CsvParticipantMapper.IsFirstNameCaption("First name"));
    }

    [Fact]
    public void CsvParser_RowWiderThanTheFirst_WidensTheTable()
    {
        var parsed = new CsvParser().Parse("Коваль Олег;2008\nБондар Ірина;2010;Азимут\nШевченко Андрій;1995;;\n");
        Assert.Equal(3, parsed.Header.Count);
        Assert.Equal(["Коваль Олег", "2008", ""], parsed.Header);
        Assert.All(parsed.Rows, r => Assert.Equal(3, r.Count));
        Assert.Null(parsed.SheetFirstColumn);
    }

    [Fact]
    public void Xlsx_HeaderlessSheet_KeepsItsColumnLettersNumbersAndDates()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Учасники");
        for (var i = 0; i < 3; i++)
        {
            sheet.Cell(3 + i, 3).Value = Surnames[i] + " " + FirstNames[i];
            sheet.Cell(3 + i, 4).Value = new DateTime(2000 + i, 5, 16);
            sheet.Cell(3 + i, 5).Value = 8001234 + i;
        }
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        var data = new XlsxParser().Parse(stream.ToArray());
        Assert.Equal(3, data.SheetFirstColumn);
        Assert.Equal(["Коваль Олег", "16.05.2000", "8001234"], data.Header);
        Assert.Equal("C", CsvParticipantData.ColumnLetters(3));
        Assert.Equal("AA", CsvParticipantData.ColumnLetters(27));

        var vm = new CsvMappingViewModel(Localization, data);
        Assert.False(vm.HasHeader);
        Assert.Equal(ColumnName("C"), vm.PreviewColumns[0].Option.Label);
        Assert.Equal(3, vm.RowCount);
        Assert.Equal(0, Mapped(vm, ImportTarget.FullName));
        Assert.Equal(1, Mapped(vm, ImportTarget.BirthDate));
        Assert.Equal(2, Mapped(vm, ImportTarget.Chip));
    }

    // ── The mapping window ──

    private static ILocalizationService Localization => Sp.GetRequiredService<ILocalizationService>();

    private static string ColumnName(string n) => string.Format(Localization.Get("CsvImport.ColumnName"), n);

    private static CsvFieldMapping Row(CsvMappingViewModel vm, ImportTarget target) => vm.Fields.Single(f => f.Target == target);

    private static int Mapped(CsvMappingViewModel vm, ImportTarget target) => Row(vm, target).SelectedColumn.Index;

    [Fact]
    public async Task Window_PreviewHeaderSwitchAndManualChoices()
    {
        var rows = Registration(25);
        var file = new CsvParticipantData { Header = rows[0], Rows = rows.Skip(1).ToList() };
        var vm = new CsvMappingViewModel(Localization, file, fields: [Sex]);

        // Detected: no header. 25 rows to import, 20 in the preview, columns named «Колонка N».
        Assert.False(vm.HasHeader);
        Assert.Equal(25, vm.RowCount);
        Assert.Equal(20, vm.PreviewRowNumbers.Count);
        Assert.Equal(10, vm.PreviewColumns.Count);
        Assert.All(vm.PreviewColumns, c => Assert.Equal(20, c.Cells.Count));
        Assert.Equal(rows[0][0], vm.PreviewColumns[0].Cells[0].Text);
        Assert.Equal(ColumnName("1"), vm.PreviewColumns[0].Option.Label);
        Assert.Equal(Localization.Get("CsvImport.Skip"), vm.SkipTarget.Label); // not the raw key

        // Guessed by the values, marked so, shown above the preview's columns too.
        var name = Row(vm, ImportTarget.FullName);
        Assert.Equal(0, name.SelectedColumn.Index);
        Assert.True(name.IsGuessed);
        Assert.Same(name, vm.PreviewColumns[0].SelectedTarget);
        Assert.True(vm.PreviewColumns[0].IsGuessed);
        Assert.Equal(3, Mapped(vm, ImportTarget.Club));

        // The user moves «Клуб» to the regions column by hand…
        var club = Row(vm, ImportTarget.Club);
        club.SelectedColumn = vm.Columns[5];
        Assert.True(club.IsManual);
        Assert.False(club.IsGuessed);

        // …then says the first row is a header: captions from it, one row fewer, the guesses re-run, the hand pick stays.
        vm.HasHeader = true;
        Assert.Equal(24, vm.RowCount);
        Assert.Equal(rows[0][0], vm.PreviewColumns[0].Option.Label);
        Assert.Equal(rows[1][0], vm.PreviewColumns[0].Cells[0].Text);
        Assert.Equal(0, Mapped(vm, ImportTarget.FullName));
        Assert.Equal(4, Mapped(vm, ImportTarget.Club));
        Assert.Same(club, vm.PreviewColumns[4].SelectedTarget);
        vm.HasHeader = false;
        Assert.Equal(4, Mapped(vm, ImportTarget.Club));
        Assert.Equal(25, vm.RowCount);

        // A pick above a preview column takes the column; the column it left shows nothing.
        vm.PreviewColumns[3].SelectedTarget = club;
        Assert.Equal(3, Mapped(vm, ImportTarget.Club));
        Assert.Same(vm.SkipTarget, vm.PreviewColumns[4].SelectedTarget);
        vm.PreviewColumns[0].SelectedTarget = vm.SkipTarget;
        Assert.True(Row(vm, ImportTarget.FullName).SelectedColumn.IsSkip);

        vm.PreviewColumns[0].SelectedTarget = name;
        vm.ConfirmCommand.Execute(null);
        var result = (await vm.Completion)!;
        Assert.False(result.HasHeader);
        Assert.Equal(25, result.File!.Rows.Count);
        Assert.Equal(rows[0], result.File.Rows[0]);
        Assert.Equal(0, result.Map[ImportTarget.FullName]);
        Assert.Equal(3, result.Map[ImportTarget.Club]);
    }

    [Fact]
    public void Window_HeaderFile_NamesFirstThenValues_RememberedMappingAsIs()
    {
        // «ПІБ» and «Колектив» are known captions; «Рік» and «XYZ» are not — their values decide. «Група» holds clubs,
        // but a caption match is never overridden.
        var rows = Registration(8);
        var file = new CsvParticipantData
        {
            Header = ["ПІБ", "Рік", "XYZ", "Колектив", "Група"],
            Rows = rows.Select(r => (IReadOnlyList<string>)[r[0], r[1], r[2], r[3], r[3]]).ToList(),
        };
        var vm = new CsvMappingViewModel(Localization, file);
        Assert.True(vm.HasHeader);
        Assert.Equal(0, Mapped(vm, ImportTarget.FullName));
        Assert.False(Row(vm, ImportTarget.FullName).IsGuessed);
        Assert.Equal(1, Mapped(vm, ImportTarget.BirthDate));
        Assert.True(Row(vm, ImportTarget.BirthDate).IsGuessed);
        Assert.Equal(3, Mapped(vm, ImportTarget.Club));
        Assert.Equal(4, Mapped(vm, ImportTarget.Group));

        // A remembered mapping for these headers is the user's choice: taken as it is, nothing guessed on top.
        var remembered = new CsvMappingViewModel(Localization, file,
            template: new Dictionary<string, string> { ["FullName"] = "ПІБ", ["Club"] = "Колектив" });
        Assert.True(remembered.HasHeader);
        Assert.Equal(0, Mapped(remembered, ImportTarget.FullName));
        Assert.Equal(3, Mapped(remembered, ImportTarget.Club));
        Assert.True(Row(remembered, ImportTarget.BirthDate).SelectedColumn.IsSkip);
        Assert.DoesNotContain(remembered.Fields, f => f.IsGuessed);
    }
}
