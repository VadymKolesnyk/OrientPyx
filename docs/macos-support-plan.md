# Повноцінна робота на macOS

> Статус: **реалізовано** (2026-12-06), етапи A–E; не перевірено на справжньому принтері й у бандлі (сповіщення). Обсяг: друк, системні сповіщення на фініші, гарячі клавіші,
> моноширинні шрифти, тексти з «Windows». **Поза обсягом:** підпис / нотаризація Apple (потрібен Developer ID) і
> перевірка програми SPORTident для зчитування на Mac.

## Рішення (2026-12-06)

| Питання | Рішення |
|---|---|
| Linux | Друк через CUPS вмикається **мовчки** (`IsSupported` = є CUPS); Linux не тестуємо й не документуємо. |
| Модифікатори на Mac | Клавіші — **Cmd і Ctrl**; клік з модифікатором — лише Cmd. |
| «Ctrl» на сайті | **Не міняємо**: автозаміна на «⌘» лише в самій програмі. |
| Підпис Apple | **Не буде** найближчим часом → робимо все, що можливо без нього (етап E — проба з ad-hoc підписом, без Developer ID). |
| Системний діалог друку | **Ні**: друк одразу на принтер із налаштувань, як на Windows. |
| Термопринтери | Під рукою немає, але потрібна **підтримка всіх** — і з драйвером CUPS, і без (режим ESC/POS, A2b). Перевірка спершу через «Зберегти як PDF». |
| Хто перевіряє на Mac | Власник, на цьому Mac, **після кожного етапу**. |
| Порядок | За планом: **A → B → C → E → D**. |

## Що є зараз

| Що | Стан на macOS | Де |
|---|---|---|
| Друк чеків, сплітів, призерів, відомості A4 | Немає: GDI (`System.Drawing.Printing`) з .NET 7 поза Windows кидає виняток; `IsSupported = IsWindows()` | `DataAccess/Printing/SplitPrintService.cs`, `StatementPrintService.cs` |
| Системне сповіщення на фініші | Немає: `CanShowNotifications = WindowsToasts.IsSupported` (звук `afplay` і підстрибування Dock працюють) | `Presentation/Services/DesktopAlerts.cs` |
| Гарячі клавіші | Ctrl+Z/Y — і Ctrl, і Cmd; решта (Ctrl+P/F/H/A/C/V/B/I/E, Ctrl+клік, Ctrl+Delete) — лише `KeyModifiers.Control` | див. етап B |
| Моноширинний шрифт в UI | `"Consolas,monospace"` — на Mac Consolas немає, `monospace` Avalonia не знає → Inter, колонки «пливуть» | 14 файлів `.axaml`, див. етап C |
| Тексти | «сповіщення Windows», «панель задач», «(лише Windows)» | 11 ключів, див. етап D |

Усе інше, що залежить від ОС (відкриття файлів, `.opyx`, папка даних, Velopack, мережевий режим, звук, MCP),
на macOS уже працює — перевірено по коду.

---

## Етап A. Друк (macOS + бонусом Linux)

### Рішення

Розкладку (що де на чеку / A4) лишаємо **одну**, малює вона на абстрактне «полотно». Два бекенди:

- **Windows** — GDI, як зараз (поведінка не змінюється, драйвери термопринтерів уже перевірені на фініші).
- **macOS / Linux** — SkiaSharp → PDF (`SKDocument.CreatePdf`) → CUPS (`lp`).

Чому не нативний `NSPrintOperation`: interop з AppKit (класи, делегати, головний потік) — багато коду заради того
самого результату. CUPS — це і є система друку macOS, `lp` / `lpstat` є на кожному Mac і більшості Linux. Той
самий підхід, що `afplay` для звуку.

SkiaSharp уже в процесі (через `Avalonia.Skia`, версія **3.119.4**) — посилання з DataAccess на пакет
`SkiaSharp` тієї самої версії шарів не порушує (інфраструктура), нової нативної бібліотеки в пакеті не з'являється.
Версію тримати рівною Avalonia-шній (інакше два різні `libSkiaSharp`); для тестів потрібні
`SkiaSharp.NativeAssets.macOS` / `.Win32` / `.Linux` — перевірити, чи приходять транзитивно в тестовий проєкт.

### A1. Полотно і перенесення рендерерів

`DataAccess/Printing/` (усе `internal`):

- `IPrintCanvas` — мінімум, який реально використовують рендерери:
  `MeasureText(text, font)`, `DrawText(text, font, x, y, align)`, `DrawText(text, font, rect, align, ellipsis)`,
  `DrawLine`, `DrawRect`, `FontHeight(font)`. Одиниці — **сотні частки дюйма** (як GDI-сторінка зараз), щоб
  арифметику рендерерів не чіпати.
- `PrintFont` — record (роль: `Mono` / `Serif`, розмір pt, жирність). Ім'я гарнітури вибирає бекенд:
  Mono = Consolas (Windows) / Menlo (macOS) / DejaVu Sans Mono (Linux); Serif = Times New Roman (є на Mac).
- `GdiPrintCanvas` (`[SupportedOSPlatform("windows")]`) — обгортка над `Graphics`, `StringFormat.GenericTypographic`
  там, де він уже стоїть.
- `SkiaPrintCanvas` — над `SKCanvas` з `Scale(0.72f)` (1/100" → pt), `SKFont` + `SKTypeface.FromFamilyName`.
- `ReceiptRenderer`, `WinnersRenderer`, `StatementRenderer` переписати з `Graphics` на `IPrintCanvas`.
  Їхні `OnPrintPage(object, PrintPageEventArgs)` стають `Render(IPrintCanvas, PageArea) → (usedHeight, hasMore)`;
  GDI-обробник `PrintPage` — тонкий адаптер. `RollPaper` і `PrintPageArea` лишаються GDI-only.

Ризик: `MeasureString` GDI і Skia міряють по-різному (GDI додає поля). Підбір розміру шрифту під ширину стрічки
(`FitFontSize`) уже міряє найширший рядок — він підлаштується сам, але рамка пропущеного КП
(`DigitHeightEm`, `FramePad*`) підібрана під Consolas — звірити з Menlo на папері.

### A2. Бекенд CUPS

- `CupsPrinting` (`internal static`):
  - `IsAvailable` — `lp` і `lpstat` знайдені (`/usr/bin`), результат кешується;
  - `GetPrinters()` — `lpstat -e` (по рядку на чергу), принтер за замовчуванням — `lpstat -d` першим;
  - `Print(pdfPath, printer, PaperRequest, ct)` — `lp -d <printer> -o media=<…> -o print-scaling=none
    [-o landscape] <file>`, `ArgumentList` (без shell), тайм-аут 30 с, ненульовий код → `PrintFailedException`
    з текстом stderr; тимчасовий PDF у `Path.GetTempPath()`, видаляється після `lp`.
  - Збирання аргументів — окрема чиста функція (тестується без принтера).
- **Чек (рулон)**: два проходи. Перший — рендер на `SKPictureRecorder` з висотою «скільки завгодно», звідти
  фактична висота; другий — PDF-сторінка `ширина рулону × висота`, `media=Custom.<W>x<H>mm`. Так стрічка
  обрізається одразу після тексту (на Windows те саме робить драйвер). Мінімальна висота — 50 мм.
- **A4**: багатосторінковий PDF (цикл, поки рендерер каже `hasMore`), `media=A4`, альбомна — сторінка
  297×210 у PDF (не `-o landscape`, щоб драйвер не повертав удруге).
- Якщо драйвер термопринтера не приймає `Custom.*` — запасний варіант: `media=` найближчого розміру зі списку
  `lpoptions -p <printer> -l` (`PageSize`) тієї самої ширини, аналог `RollPaper.Choose`. Робимо одразу (принтера
  для перевірки немає, а підтримка потрібна для всіх): спершу `Custom`, якщо `PageSize` його не пропонує — найближчий.

### A2b. Термопринтери без драйвера — ESC/POS (raster)

Майже всі чекові принтери (Epson, Xprinter, Rongta, HPRT, безіменні 58/80 мм) розуміють ESC/POS. Для тих, що на Mac
не мають драйвера CUPS, друкуємо **растр** — той самий рендер, що й PDF, тому чек виглядає однаково:

- Рендер `ReceiptRenderer` / `WinnersRenderer` через `SkiaPrintCanvas` у монохромний `SKBitmap` з роздільністю
  203 dpi (8 точок/мм): друкована ширина 384 точки (58 мм рулон) / 576 точок (80 мм), висота — за вмістом.
- Поріг у 1 біт на точку, команди: `ESC @` (скидання), `GS v 0` смугами по ≤ 255 рядків (буфер дешевих принтерів),
  подача 4–5 рядків, `GS V 66 0` (часткова обрізка; принтер без ножа її ігнорує).
- Відправка: `lp -d <черга> -o raw <файл.bin>`. Черга — «сира» (без драйвера), її додає користувач (інструкція
  на сайті: «Принтери і сканери → + → Generic / без драйвера» або `lpadmin -p Thermal -E -v usb://… -m raw`;
  `-m raw` у CUPS 2.x застарілий, але на macOS працює — перевірити на пробі).
- **Вибір режиму** в «Параметри друку» (лише не на Windows): «Через драйвер» / «ESC/POS (без драйвера)» /
  «Авто» (за замовчуванням). «Авто» = ESC/POS, коли черга сира (`lpstat -l -p` / `lpoptions`: модель «Local Raw
  Printer» або немає `PageSize`), інакше драйвер. Ширина друкованої області для 58/80 мм — з налаштування ширини,
  без нового поля (точки виводимо з мм). Зберігається в `PrintSettings` (нове поле `Mode`, за замовчуванням
  `Auto` — старі збереження читаються без змін); новий текст — у обидва JSON.
- A4 (відомість) — лише через драйвер (ESC/POS для A4 не буває).
- Тести: байти для крихітного растра (заголовок `GS v 0`, ширина в байтах, розбиття на смуги), вибір «Авто»
  за виводом `lpoptions`.

### A3. Сервіси

- `SplitPrintService` / `StatementPrintService`: вибір бекенда за ОС —
  `IsSupported = IsWindows() || (!IsWindows() && CupsPrinting.IsAvailable)`.
  `GetInstalledPrinters` / `PrintAsync` / `PrintWinnersAsync` — гілка Windows як зараз, інакше CUPS. Робота —
  у `Task.Run`, як зараз.
- Інтерфейси (`ISplitPrintService`, `IStatementPrintService`) **не змінюються** (сигнатури ті самі), лише
  коментарі «Windows-only» → «Windows (GDI) або macOS/Linux (CUPS)». `PrintNotSupportedException` лишається для
  системи без CUPS; повідомлення — нейтральне.
- `A4PrintSettings` — коментар «installed Windows printer» → «installed system printer». Збережене ім'я принтера
  на машині — локальне налаштування, міграція не потрібна.
- Presentation (`PrintSettingsViewModel`, `A4PrintSettingsViewModel`, `FinishReadViewModel`, `StatementViewModel`,
  `WinnersPrintFlow`, `StatementFlow`) уже питають `IsSupported` — змін, крім текстів, не має бути.
  Перевірити «Тестовий друк» у налаштуваннях.

### A4. Тести

- Рендерери через `SkiaPrintCanvas` у PNG (без принтера, на будь-якій ОС): чек сплітів (звичайна дистанція, з
  балами, з пропущеним КП, естафета), призери, відомість на 2+ сторінки. Перевірки: без винятків, висота > 0,
  жоден рядок не виходить за ширину 56/80 мм, кількість сторінок відомості.
- `CupsPrinting`: аргументи `lp` для чека 56/80 мм, A4 книжкова/альбомна; розбір виводу `lpstat -e` / `-d`.
- Наявні тести результатів/протоколів не мають змінитися.

### A5. Ручна перевірка на Mac (обов'язково)

1. «Зберегти як PDF» (віртуальний принтер macOS) — чек 80 мм, 56 мм, призери, відомість книжкова/альбомна.
   Растр ESC/POS — перевірити, записавши `.bin` у файл і переглянувши декодований PNG (тест-утиліта), поки
   принтера немає.
2. Коли з'явиться термопринтер: з драйвером CUPS і як сира черга (ESC/POS) — ширина, відступ зліва, обрізка після
   тексту, кирилиця, рамки пропущених КП.
3. Автодрук на фініші: 10+ зчитувань поспіль — порядок, без пропусків, UI не підвисає (`UiStallWatchdog`).
4. Регресія на Windows: ті самі чеки на тому самому принтері — без змін.

---

## Етап B. Гарячі клавіші (Cmd на Mac)

### Правило

- **Клавіатурні комбінації**: «командна клавіша» = Cmd (Meta) на macOS, Ctrl деінде. На Mac Ctrl теж приймаємо
  (поза текстовим полем), щоб звичка з Windows не ламалася — як уже зроблено для Ctrl/Cmd+Z.
- **Клік з модифікатором** (Ctrl+клік = видалити без підтвердження, Ctrl+клік у виділенні): на Mac **лише Cmd** —
  Ctrl+клік на Mac означає контекстне меню.
- Вбудовані комбінації `TextBox` (копіювати/вставити/скасувати в полі) Avalonia вже робить платформно — не чіпаємо.

### Що зробити

- `Presentation/Services/PlatformKeys.cs`: `IsCommand(KeyModifiers)` (клавіші), `IsCommandClick(KeyModifiers)`
  (клік), `Format("Ctrl+Shift+E")` → `⇧⌘E` на Mac, без змін деінде.
- Замінити перевірки (`KeyModifiers.Control`):
  - `Controls/Sheet/SheetTable.cs` — 2525 (Ctrl при кліку → `IsCommandClick`), 3041/3054 (H), 3186 (F),
    3256/3359 (V), 3338, 3344 (A), 3352 (C), 3412 (Delete);
  - `Views/Pages/FinishReadView.axaml.cs:72` (P), `RelayTeamsView.axaml.cs:66` (B),
    `ParticipantsView.axaml.cs:235` (I / E / P з Shift);
  - `_deleteCtrlDown` (клік) у `ChipsView`, `ControlPointsView`, `EntryFeesView`, `GroupsView`, `RelayTeamsView`,
    `RanksView`, `ClubsView`, `CompetitionDaysView`, `DusshView`, `RegionsView`;
  - `MainWindow.axaml.cs:212` — перевести на `PlatformKeys.IsCommand` (поведінка та сама).
  Порівняння `e.KeyModifiers == KeyModifiers.Control` — замінювати з урахуванням Shift (Ctrl+P ≠ Ctrl+Shift+P).
- Підказки в меню: `SheetTable.cs` 2910–2959 і `SheetHeaderPanel.cs:515` (`"Ctrl+Z"`, `"Ctrl+C"`, `"Ctrl+H"` …) →
  `PlatformKeys.Format(...)`; у `ParticipantsView.axaml` (`Text="Ctrl+I"` тощо, клас `gesture`) — через
  конвертер `PlatformKeyText` (або значення з VM).
- Тексти в локалізації з «Ctrl+» (15 ключів: `FinishRead.Print.Tooltip`, `Sheet.Search.Tooltip`,
  `Groups.Merge.Message`, `RelayTeams.AssignNumbers.Hint`, `Help.*.How` ×11): `LocalizationService.Get` на macOS
  замінює `Ctrl+Shift+` → `⇧⌘`, `Ctrl+` → `⌘` (одне місце, JSON не дублюємо). Тест: жоден ключ після заміни
  не містить «Ctrl» на macOS-гілці. Сайт **не міняємо** (рішення): там лишається «Ctrl».
- Тест (headless): Meta+F фокусує пошук, Meta+A виділяє все, Meta+клік на кнопці видалення не питає — з
  підміною платформи в `PlatformKeys` (статичний перемикач для тестів).

---

## Етап C. Моноширинні шрифти

- `App.axaml`: ресурс `<FontFamily x:Key="MonoFont">Consolas, Menlo, DejaVu Sans Mono, Courier New</FontFamily>`.
- Усі `FontFamily="Consolas…"` → `{StaticResource MonoFont}`: `App.axaml:97`, `NetworkView`, `SettingsView`,
  `MonitorResultsView`, `PointsView` (×3), `OnlineResultsView`, `DrawView`, `FinishReadView`, `GroupsView`,
  `StartOrderView`, `CoursePatternHelpView`, `CoursePatternCheckView` (×3), `CoursePatternVariantsView` (×2),
  `DrawClashHelpView`.
- Перевірка: на Mac звіряння варіантів дистанції і довідки шаблонів — колонки рівні. Times New Roman у
  попередніх переглядах протоколів на Mac є — не чіпаємо.

---

## Етап D. Тексти без «Windows»

Обидва файли (`uk-UA.json`, `en-US.json`):

| Ключ | Було | Стане |
|---|---|---|
| `FinishAlerts.Column.System` | Сповіщення Windows | Системні сповіщення |
| `FinishAlerts.SystemTooltip`, `FinishAlerts.ShowSystemExample` | …Windows («Система → Сповіщення») | загальний текст + окремі ключі `*.Windows` / `*.Mac` для шляху в налаштуваннях системи (VM вибирає за ОС) |
| `FinishAlerts.Intro`, `FinishRead.AutoRead.Alerts.Tooltip`, `FinishAlerts.Flash`, `FinishAlerts.ShowFlashExample` | панель задач, Windows | «блимає кнопка на панелі задач (на Mac — підстрибує іконка в Dock)», «системне сповіщення» |
| `Print.Unsupported` | Друк підтримується лише на Windows. | Друк недоступний: у системі не знайдено служби друку (CUPS). |
| `Help.FinishRead.How`, `Help.Protocols.How` | (лише Windows) | прибрати |
| `Help.Network.How` | Windows може попросити підтвердження адміністратора | «система може попросити пароль адміністратора» |

Сайт (`website/content/`): прибрати «лише Windows» і «сповіщення Windows» (про Cmd — нічого, рішення) — у першу
чергу `race-day/finish.md` (10 місць), далі `guides/relay.md`, `prepare/draw.md`, `start/assistant.md`,
`guides/standard-plugins.md`. Для друку на Mac — короткий розділ «Друк на macOS» (принтер має бути доданий у
«Системні параметри → Принтери і сканери»); термопринтер — або з драйвером CUPS від виробника, або як черга без
драйвера в режимі «ESC/POS» (A2b, з покроковою інструкцією).

---

## Етап E. Системні сповіщення на macOS

### Рішення

`UNUserNotificationCenter` (UserNotifications.framework) через Objective-C runtime — тим самим способом, що вже
підстрибування Dock (`objc_msgSend` у `DesktopAlerts.NativeMethods`). Окремий клас
`Presentation/Services/MacNotifications.cs` — дзеркало `WindowsToasts`:

- `IsSupported` — macOS 11+ **і** програма запущена з бандла (`NSBundle.mainBundle.bundleIdentifier` не null);
  `dotnet run` бандла не має → сповіщень немає, як і зараз.
- Дозвіл — `requestAuthorizationWithOptions:completionHandler:` один раз при першому показі (або при
  відкритті «Налаштування сповіщень»). Обробник-блок — мінімальна реалізація Block ABI (структура + вказівник
  на функцію); якщо дозволу немає — тихо нічого не робимо, звук лишається основним сигналом.
- Показ — `UNMutableNotificationContent` (title, body, **без звуку** — `sound = nil`, наші сигнали грають окремо),
  `threadIdentifier = "finish"`; ідентифікатор запиту `collect-chip` для прокатного чіпа (новий замінює
  попередній, як тег на Windows), унікальний — для невідомого чіпа; `interruptionLevel = timeSensitive` для
  невідомого чіпа (macOS 12+; без entitlement працює як «активне»).
- Клік — без делегата: клік по сповіщенню за замовчуванням активує програму; вікно розгортаємо в обробнику
  активації (як `onActivated` у Windows).
- `DesktopAlerts.CanShowNotifications = WindowsToasts.IsSupported || MacNotifications.IsSupported`;
  `Notify` — гілка за ОС. Перемикачі `*SystemNotification` у `IUiPreferencesService` — спільні.

### Ризики — спершу проба

Як для Windows (`docs/system-notifications-plan.md`), спочатку проба на справжньому Mac з **встановленою**
збіркою:

1. Чи показуються сповіщення в бандлі з **ad-hoc підписом** (`codesign -s -`, безкоштовно; на Apple Silicon
   кожен бандл і так має щонайменше ad-hoc підпис). Developer ID не буде (рішення), тож якщо без нього не працює —
   етап E закриваємо: `CanShowNotifications` на Mac лишається false, колонка прихована, звук + Dock як зараз.
   Якщо працює з ad-hoc — перевірити, що `build/publish-mac.sh` без `SIGN_APP_IDENTITY` дає саме такий бандл
   (vpk підписує ad-hoc сам) і що дозвіл переживає автооновлення (ad-hoc підпис змінюється з кожною збіркою —
   можливо, macOS питатиме дозвіл після кожного оновлення; тоді — задокументувати).
2. Чи виникає запит дозволу і чи потрапляє OrientPyx у «Системні параметри → Сповіщення».
3. Клік → вікно на передньому плані.
4. Заміна `collect-chip` новим, `timeSensitive` у режимі «Зосередження».

Запасний варіант (якщо UN недоступний без підпису): не робити `osascript display notification` — сповіщення
приходить від «Редактора скриптів» і клік відкриває його, а не OrientPyx. Краще лишити звук + Dock.

---

## Порядок і обсяг

| # | Етап | Оцінка | Залежності |
|---|---|---|---|
| 1 | A1 полотно + перенесення рендерерів (Windows без змін) | 1–1,5 дня | — |
| 2 | A2–A4 CUPS, сервіси, тести | 1 день | 1 |
| 2b | A2b ESC/POS растр + режим у налаштуваннях | 1 день | 2 |
| 3 | A5 перевірка на Mac (PDF зараз, термопринтер — коли буде) + підгонка | 0,5–1 день | 2, 2b |
| 4 | B гарячі клавіші | 0,5–1 день | — |
| 5 | C шрифти | 1–2 год | — |
| 6 | E проба сповіщень (ad-hoc) → реалізація або закриття | 0,5 дня проба + 1 день | бандл на Mac |
| 7 | D тексти + сайт | 2–3 год | після A і E (тексти про друк і сповіщення) |

Порядок — A → B → C → E → D (рішення); після кожного етапу — перевірка власником на Mac. Після реалізації: `dotnet test tests/OrientPyx.Tests.sln`, оновити
`.claude/rules/packaging.md` (рядок «GDI printing … Windows-only» → нова схема), `.claude/rules/finish-alerts.md`
(сповіщення macOS) і розділ «Platforms & packaging» у `CLAUDE.md`; новий файл правил
`.claude/rules/printing.md` (полотно, бекенди, CUPS) + рядок у списку підсистем.

## Чого не робимо

- Текстовий ESC/POS (вбудовані шрифти принтера, кодові сторінки для кирилиці) — лише растр, він однаковий для всіх.
- Прямий доступ до USB / послідовного порту в обхід CUPS.
- Нативний `NSPrintOperation` / системний діалог друку.
- Підпис Apple (Developer ID) і перевірку SPORTident на Mac (окремі задачі).
- Документацію «⌘» на сайті.


---

# План імплементації (2026-12-06)

Перевірено по коду перед початком. Відхилення від плану вище позначено **(відхилення)**.

## A. Друк

Файли `src/OrientPyx.DataAccess/Printing/` (усе `internal`, крім двох сервісів):

| Файл | Що |
|---|---|
| `PrintCanvas.cs` | `IPrintCanvas`, `IPrintFont`, `PrintTypeface { Mono, Serif }`, `PrintFontMetrics`, `PageArea`, `PageResult`, `IPageRenderer`. Одиниці — 1/100 дюйма. Методи — рівно те, що кличуть рендерери: `CreateFont`, `LineHeight` (= GDI `GetHeight`), `MeasureWidth` (= GDI `MeasureString` з полями), `MeasureTypographic`, `DrawText`, `DrawTypographic`, `DrawCentred`, `DrawCell` (вирівнювання, по центру вертикально, «…»), `DrawRect`, `DrawLine` (товщина + сірий), `Metrics` (висота / em / ascent як у GDI). |
| `GdiPrintCanvas.cs` | `[SupportedOSPlatform("windows")]`, ті самі виклики GDI, що зараз у рендерерах (байт-у-байт та сама поведінка). |
| `SkiaPrintCanvas.cs` | Над `SKCanvas`: шрифт pt → одиниці (×100/72), текст від верху рядка (`y − ascent`), «поля» GDI у `MeasureWidth` емулюються (+1/6 em), гарнітура Mono = Consolas → Menlo → DejaVu Sans Mono → Courier New, Serif = Times New Roman → Liberation Serif → DejaVu Serif. |
| `ReceiptRenderer.cs`, `WinnersRenderer.cs`, `StatementRenderer.cs` | Перенесені з `SplitPrintService.cs` / `StatementPrintService.cs` без зміни арифметики; `OnPrintPage(PrintPageEventArgs)` → `PageResult Render(IPrintCanvas, PageArea)` (`HasMore`, `UsedBottom`). Без `[SupportedOSPlatform]`. |
| `GdiPrinting.cs` | Те, що лишається тільки для Windows: `RollPaper`, `PrintPageArea`, список принтерів, адаптер `PrintPage` → `Render`. |
| `CupsPrinting.cs` | `IsAvailable` (`/usr/bin/lp` + `lpstat`), `GetPrinters` (`lpstat -e`, за замовчуванням першим — `lpstat -d`; усе з `LC_ALL=C`, бо вивід локалізований), `ReadQueue(printer)` → `CupsQueue` (сира чи з драйвером, розміри паперу з PPD `/etc/cups/ppd/<черга>.ppd`: `*PaperDimension`, `*CustomPageSize`), `BuildLpArguments` (чиста функція), `Submit` (`lp`, тайм-аут 30 с, stderr у виняток). |
| `CupsPaper.cs` | Вибір `media` для рулону: `Custom.WxHmm` якщо драйвер приймає довільний розмір (або PPD не прочитано), інакше найдовший рулон тієї ширини (як `RollPaper.Choose`). |
| `PdfPrintJob.cs` | Рулон: рендер один раз у `SKPicture` (висота = вміст), PDF-сторінка ширина × (вміст + 4 мм) або вибраного рулону; A4: сторінка за сторінкою в `SKDocument.CreatePdf`, поля 0,5″ як у GDI. |
| `EscPosRaster.cs` | `SKPicture` → монохромний растр 203 dpi (384 / 576 точок) → `ESC @`, `GS v 0` смугами ≤ 255 рядків, `ESC d 4`, `GS V 66 0`. |
| `SplitPrintService.cs`, `StatementPrintService.cs` | `IsSupported = IsWindows() \|\| CupsPrinting.IsAvailable`; Windows — як було, інакше CUPS (рулон: сира черга → ESC/POS, інакше PDF; A4 — PDF). |

- **(відхилення)** Режиму «Через драйвер / ESC/POS / Авто» в налаштуваннях **немає** — лише «Авто» (сира черга → ESC/POS). Окреме поле потребувало б міграції `app.db` і зміни `IAppStore`; а «перемкнути режим» для користувача = додати принтер як чергу без драйвера. Можна додати пізніше, якщо знадобиться.
- `OrientPyx.DataAccess.csproj`: `SkiaSharp` 3.119.4 (як в `Avalonia.Skia` 12.0.4). Нативні бібліотеки приходять з Avalonia в застосунку і в тестах.
- Інтерфейси `ISplitPrintService` / `IStatementPrintService` — без зміни сигнатур, лише коментарі; `PrintNotSupportedException` — нове повідомлення.
- Тести `tests/OrientPyx.Tests/Core/PrintRenderingTests.cs`: рендер чеків (звичайний, з балами, MP з рамками, 56/80 мм), призерів і відомості (2+ сторінки) через Skia — без винятків, текст у межах ширини; PDF починається з `%PDF`; ESC/POS — заголовок, ширина в байтах, смуги; `BuildLpArguments`; розбір PPD і `lpstat`; вибір паперу.

## B. Клавіші

- `Presentation/Services/PlatformKeys.cs`: `IsMac` (перемикач для тестів), `HasCommand(m)` (Ctrl, на Mac ще й Cmd), `IsCommandClick(m)` (Ctrl, на Mac — лише Cmd), `Format("Ctrl+Shift+E")` → `⇧⌘E` на Mac.
- Замінити всі 24 перевірки `KeyModifiers.Control` (список у етапі B вище + `ParticipantsView:235`). Точні порівняння `== KeyModifiers.Control` (`FinishReadView:72`, `RelayTeamsView:66`) → `PlatformKeys.IsCommandOnly`.
- Підказки: `SheetTable` / `SheetHeaderPanel` (`"Ctrl+…"` → `PlatformKeys.Format`), `ParticipantsView.axaml` (11 `Text="Ctrl+…"`) → розширення розмітки `{services:Gesture 'Ctrl+I'}`.
- Тексти: `JsonLocalizationService` на Mac при завантаженні замінює `Ctrl+Shift+X` → `⇧⌘X`, `Ctrl+X` → `⌘X`, окреме «Ctrl» → «Cmd» (крім «Ctrl і колесо миші» в `Help.Splits.How` — це масштаб у браузері). Тест на заміну.

## C. Шрифти

`App.axaml`: `<FontFamily x:Key="MonoFont">Consolas, Menlo, DejaVu Sans Mono, Courier New</FontFamily>`; 22 місця `FontFamily="Consolas…"` → `{StaticResource MonoFont}`.

## E. Сповіщення macOS

`Presentation/Services/MacNotifications.cs` — ObjC runtime (як `BounceDockIcon`): завантажити `UserNotifications.framework`; `IsSupported` = macOS 11+ і `NSBundle.mainBundle.bundleIdentifier` не null (інакше `currentNotificationCenter` падає); делегат — клас, створений у runtime (`objc_allocateClassPair`): `willPresentNotification` → банер навіть коли програма спереду (для прикладу в налаштуваннях), `didReceiveNotificationResponse` → розгорнути вікно; дозвіл — `requestAuthorizationWithOptions:` з блоком (мінімальний Block ABI); показ — `UNMutableNotificationContent` без звуку, `collect-chip` замінює попереднє, невідомий чіп — `timeSensitive` (macOS 12+). `DesktopAlerts.CanShowNotifications` / `Notify` — гілка за ОС. Перевірка — лише в бандлі (`.app`) на Mac.

## D. Тексти й документація

Ключі з таблиці етапу D в обох JSON; `Print.Unsupported`; нові `*.Mac`-варіанти не потрібні — нейтральні формулювання. Сайт: `race-day/finish.md` та ін. — без «лише Windows»; розділ «Друк на macOS». Правила: `.claude/rules/printing.md` (новий), `packaging.md`, `finish-alerts.md`, `CLAUDE.md` (Platforms), рядок у списку підсистем.

## Перевірка

`dotnet build` (app + plugins), `dotnet test tests/OrientPyx.Tests.sln` повністю; на цьому Mac — PDF чека й відомості через той самий код (тест-утиліта пише файли в scratchpad), ESC/POS → PNG.
