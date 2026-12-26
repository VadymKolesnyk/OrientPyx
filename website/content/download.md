---
hide:
  - toc
---

# Завантажити OrientPyx

Безкоштовно для Windows і macOS. Нічого додатково встановлювати не треба.
{ .dl-lead }

<p class="dl-phone" hidden>OrientPyx працює на комп'ютері. Відкрийте цю сторінку на Windows або Mac.</p>

<div class="dl-grid" markdown>

<div class="dl-card" data-os="windows" markdown>

:fontawesome-brands-windows:{ .dl-icon }

### Windows {#windows}

Windows 10 або 11, 64-розрядна

[:material-download: Завантажити](https://github.com/VadymKolesnyk/OrientPyx/releases/latest/download/OrientPyx-win-Installer.exe){ .md-button .md-button--primary .dl-main data-asset="OrientPyx-win-Installer.exe" }

<p class="dl-meta" data-meta="OrientPyx-win-Installer.exe"></p>

Інші варіанти:

- [Портативна версія](https://github.com/VadymKolesnyk/OrientPyx/releases/latest/download/OrientPyx-win-Portable.zip){ data-asset="OrientPyx-win-Portable.zip" } — без встановлення

</div>

<div class="dl-card" data-os="mac" data-arch="arm" markdown>

:fontawesome-brands-apple:{ .dl-icon }

### Mac з Apple M {#mac-apple}

Процесор Apple M1 або новіший

[:material-download: Завантажити](https://github.com/VadymKolesnyk/OrientPyx/releases/latest/download/OrientPyx-osx-arm64-Setup.pkg){ .md-button .md-button--primary .dl-main data-asset="OrientPyx-osx-arm64-Setup.pkg" }

<p class="dl-meta" data-meta="OrientPyx-osx-arm64-Setup.pkg"></p>

Інші варіанти:

- [Портативна версія](https://github.com/VadymKolesnyk/OrientPyx/releases/latest/download/OrientPyx-osx-arm64-Portable.zip){ data-asset="OrientPyx-osx-arm64-Portable.zip" } — без встановлення

</div>

<div class="dl-card" data-os="mac" data-arch="x86" markdown>

:fontawesome-brands-apple:{ .dl-icon }

### Mac з Intel {#mac-intel}

Процесор Intel

[:material-download: Завантажити](https://github.com/VadymKolesnyk/OrientPyx/releases/latest/download/OrientPyx-osx-x64-Setup.pkg){ .md-button .md-button--primary .dl-main data-asset="OrientPyx-osx-x64-Setup.pkg" }

<p class="dl-meta" data-meta="OrientPyx-osx-x64-Setup.pkg"></p>

Інші варіанти:

- [Портативна версія](https://github.com/VadymKolesnyk/OrientPyx/releases/latest/download/OrientPyx-osx-x64-Portable.zip){ data-asset="OrientPyx-osx-x64-Portable.zip" } — без встановлення

</div>

</div>

**Або встановіть однією командою.** Вона сама завантажить останню версію і встановить її:

=== "Windows"

    ```powershell
    powershell -c "irm https://vadymkolesnyk.github.io/OrientPyx/install.ps1 | iex"
    ```

    Вставте в командний рядок або PowerShell. Відкриється вікно встановлення, де можна вибрати папку для програми.

=== "macOS"

    ```bash
    curl -fsSL https://vadymkolesnyk.github.io/OrientPyx/install.sh | bash
    ```

    Вставте в «Термінал». Підходить для Mac і з Apple M, і з Intel.

## Встановлення {#next}

!!! warning "Система попередить про невідомого розробника"
    OrientPyx поки не має цифрового підпису, тому Windows і macOS під час першого запуску покажуть попередження або
    заблокують файл. Це очікувано. Нижче описано, як його відкрити. Якщо
    встановлювати однією командою, цих попереджень не має бути.

=== "Windows"

    1. Запустіть завантажений файл.
    2. Якщо з'явилося синє вікно «Windows protected your PC», натисніть «More info», а потім «Run anyway».
    3. Виберіть папку для програми і завершіть встановлення.
    4. Під час першого запуску виберіть папку, де зберігатимуться змагання.

    [Докладніше про встановлення на Windows](start/install.md#windows)

=== "macOS"

    !!! tip "Який у мене Mac?"
        Меню Apple → «Про цей Mac». Рядок «Чип» з Apple M… — беріть «Mac з Apple M». Рядок «Процесор» з Intel — «Mac з Intel».

    1. Відкрийте завантажений файл. macOS напише, що не може його перевірити. Натисніть «Done» («Готово»), а не
       «Move to Trash».
    2. Відкрийте системні налаштування → розділ безпеки (Privacy & Security), унизу натисніть «Open Anyway» і
       підтвердьте паролем.
    3. Пройдіть кроки встановлення. Якщо macOS так само заблокує саму програму, повторіть крок 2.
    4. Під час першого запуску виберіть папку, де зберігатимуться змагання.

    [Докладніше про встановлення на macOS](start/install.md#macos)

Програму встановлено? Проведіть [перше змагання за 15 хвилин](start/quick-start.md).

**Уже користуєтеся OrientPyx?** Завантажувати нічого не треба: програма сама повідомить про нову версію
([як оновитися](start/install.md#updates)). Що змінилося — на сторінці [Що нового](changelog.md).
