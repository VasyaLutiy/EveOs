# EveOS Starter

Открой **`EveOS.Starter.exe`** в корне проекта. Восемь разделов соответствуют подкаталогам здесь. Окно использует 42 существующих скрипта. Поиск по названию, файлу или флагу доступен через Ctrl+F.

## Обновить из dev

Заверши сессию Малой. Открой **Пилот** и нажми **Обновить из dev** слева от поиска. Если поле поиска заполнено, очисти его. Starter покажет в нижней панели три шага.

1. Получит удалённую ветку, которую отслеживает локальная `dev`, и обновит код только по прямой истории Git (fast-forward). В журнале появится короткий коммит.
2. Выполнит [сборку DirectPilot](build/build-pilot.cmd) в основной папке.
3. Вызовет [PilotKnowledge.ps1](../tools/PilotKnowledge.ps1) с `-Publish` для обновления инструкций в EveElite.

Если коммит уже актуален, сборка и публикация всё равно выполняются. Локальные изменения остаются в рабочей копии и могут попасть в сборку. При конфликте Git, другой ветке, запущенном DirectPilot из этой папки или ошибке шага цепочка остановится. Завершённые шаги сохраняются. Устрани причину из журнала и повтори обновление. Чат автоматически не открывается.

Для проверки без игры собери [Starter](../tools/Starter/Build.ps1) с `-Preview`, затем запусти [Test-UpdateDev.ps1](../tools/Starter/Test-UpdateDev.ps1). Стенд использует локальный Git и временную папку EveElite.

## Как узнать версию DirectPilot

Выбери **Новая сессия** или **Продолжить сессию**. Над заголовком видна версия локального EXE. Например, **✓ dev 2d1a930 · код PR #92** означает, что SHA-256 файла совпал с сохранённым при сборке. Первое значение указывает коммит сборки. Второе показывает последнее изменение `src` или `build-pilot.cmd` по основной линии Git. Если номер PR неизвестен, показан короткий коммит. Наведи курсор на строку для просмотра пути, полных коммитов и SHA-256.

Starter сверяет файл при выборе, перед проверкой и запуском. Версия записывается в вывод. Эта отметка не проверяет свежесть ветки на GitHub или процесс уже открытой сессии. Отдельное испытание PR использует свою сборку.

Данные сохраняются в `bin/EveOS.DirectPilot.Profile.v4.exe.build` при **Обновить из dev** с чистыми исходниками. После ручной пересборки или замены EXE проверка покажет предупреждение. Запуск остаётся доступен. Чтобы восстановить отметку, проверь изменения исходников и повтори **Обновить из dev**.

## Как запустить Малую

1. Выбери **Пилот → Новая сессия → Обычный полёт**. Если нужна история закреплённой беседы, выбери **Продолжить сессию**. Режим **Бой с рефлексом** есть у обеих и [действует до закрытия окна](../docs/BLUEPRINT.md#связка-с-малой).
2. Внизу показана команда запуска. Кнопка справа от команды копирует её для PowerShell. При наведении на **Проверить** видна отдельная команда проверки.
3. **Проверить** для DirectPilot сверяет конфигурацию без открытия чата. **Запустить** открывает интерактивный терминал Codex. Закрытие Starter оставляет терминал работающим. Заверши диалог через `/exit` после освобождения управления.

Сборки, записи и проверки с пометкой «Вывод в Starter» показывают результат и код ошибки в нижней панели. Сценарии в отдельном терминале при успехе закрывают окно. При отказе окно остаётся открытым с причиной, а код и подсказка сразу видны в нижней панели. Повторный запуск доступен после закрытия окна.

**Блокировка ввода.** Если Flight отказывает с `desktop_locked`, осмотри игру и выбери **Службы → Flight → Снять блокировку после осмотра**. В терминале нужно ввести `INSPECTED`. Службу этот режим не запускает.

Быстрые ссылки только выбирают сценарий. Кнопки доступа к папкам открывают проект и `%LOCALAPPDATA%\EveOS\Logs`.

**Границы режимов.** Команды DirectPilot используют локальные MCP и существующие разрешения. Профиль Shadow 03 ограничивает движения. Режим Motion 11D-2 использует Huge HUD. На Huge рефлекс ведёт бой только по чертежу в режиме «Бой с рефлексом», прежние разовые испытания там недоступны. Режим Flight через App Server проверяет версию CLI отдельно, см. [текущий статус](../AGENTS.md).

## Прямые вызовы из корня проекта

Для Resume укажи свои ID диалогов в `.local/sessions.json` по [примеру](../examples/sessions.example.json). Файл не попадает в репозиторий. Скрипт [Read-Session.ps1](../tools/Read-Session.ps1) проверяет формат идентификатора. Если нужного значения нет, возобновление останавливается. Обычная новая сессия обходится без него.

```powershell
.\cmd_runners\pilot\Start-Astra-Mouse.cmd --debug check
.\cmd_runners\pilot\Start-Astra-Mouse.cmd --debug
.\cmd_runners\pilot\Resume-Astra-Mouse.cmd --debug
.\cmd_runners\observe\Diagnostics.cmd errors
```

Запускай по одной нужной команде. Две обёртки в `%USERPROFILE%\EveElite` сохранили свои имена и вызывают [общий лаунчер](pilot/Resume-Astra-Mouse.cmd). Упоминания старых корневых путей в истории испытаний читаются по имени файла в каталоге ниже.

## Каталог команд

### Пилот · 2

| Сценарий | Назначение |
| --- | --- |
| [Resume-Astra-Mouse.cmd](pilot/Resume-Astra-Mouse.cmd) | Исходная беседа Малой. Поддерживает отладку, «Бой с рефлексом» (`--blueprint`, только на этот запуск) и разовые испытания Combat15, Combat120, PvE120 с опциональным MWD. `--direct` — прежний запуск без сообщений EveOS. |
| [Start-Astra-Mouse.cmd](pilot/Start-Astra-Mouse.cmd) | Новая сессия в EveElite. Включает диагностику и передаёт параметры общему лаунчеру Resume. Режимы по выбору — обычный, «Бой с рефлексом» (`--blueprint`, открывает [combat_blueprint](../docs/BLUEPRINT.md#связка-с-малой) до закрытия окна), Shadow 03 или Motion 11D-2. EveOS будит Малую [сообщениями](../arcs/architecture-2/DIRECT-PILOT.md#сообщения-eveos), `--direct` открывает сессию прежним способом без них. |

### Службы и тренажёр · 3

| Сценарий | Назначение |
| --- | --- |
| [Run-Flight.cmd](flight/Run-Flight.cmd) | Сборка управляемого Flight. Проверка разрешений и канала, Command, первый полёт через Telegram. Возможен реальный ввод. |
| [Run-Pilot.cmd](flight/Run-Pilot.cmd) | Виртуальная панель DOCK и UNDOCK. Офлайн-тест, проверка CLI и изоляции диалога, сценарии с моделью. |
| [Run-Senior.cmd](flight/Run-Senior.cmd) | Старшая, привязка и запуск Telegram, проверка ролей, сборка редактора навыков. |

### Наблюдение · 6

| Сценарий | Назначение |
| --- | --- |
| [Check-Shield.cmd](observe/Check-Shield.cmd) | Сверка щита на записи HUD с журналом боя и подсказкой клиента. Без игры. [Как читать вывод](../docs/TELEMETRY.md#сверка-щита-с-журналом-боя). |
| [Diagnostics.cmd](observe/Diagnostics.cmd) | Сводка последнего запуска, конкретный runId или последние 20 ошибок через `errors`. |
| [Start-Combat-Shadow.cmd](observe/Start-Combat-Shadow.cmd) | Пассивное наблюдение через MCP. Обычный или Motion. Длительность 1–300 с. |
| [Start-HUD-Recorder.cmd](observe/Start-HUD-Recorder.cmd) | Запись приборов через MCP Capture. Длительность 1–3600 с. По умолчанию 120 с. |
| [Watch-Chase.cmd](observe/Watch-Chase.cmd) | Правило преследования на живом экране без ввода. [Как запустить](../arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md#правило-на-живом-экране--без-ввода). |
| [Watch-Hold.cmd](observe/Watch-Hold.cmd) | Советы, как удержать назначенного врага в коридоре дистанций, и отчёт для разбора. Без ввода. Нужен паспорт корабля. [Как запустить](../arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md#держать-дистанцию--советы-без-ввода). |

### Стенды и ранние профили · 10

| Сценарий | Назначение |
| --- | --- |
| [Codex-EveOS.cmd](lab/Codex-EveOS.cmd) | Новый диалог Codex с виртуальным EveOS. |
| [Resume-Astra-Capture.cmd](lab/Resume-Astra-Capture.cmd) | Продолжение диалога с доступом только к снимкам. |
| [Resume-Astra-Click.cmd](lab/Resume-Astra-Click.cmd) | Профиль реальных кликов мышью. |
| [Resume-Astra-EveOS.cmd](lab/Resume-Astra-EveOS.cmd) | Возобновление демо без игрового ввода. |
| [Resume-Astra-Hover.cmd](lab/Resume-Astra-Hover.cmd) | Профиль наведения реального курсора. |
| [Resume-Astra-Pointer.cmd](lab/Resume-Astra-Pointer.cmd) | Профиль перемещения реального курсора. |
| [Run-Hover-Test.cmd](lab/Run-Hover-Test.cmd) | Проверка наведения на станции с подтверждением в терминале. |
| [Run-Motion11.cmd](lab/Run-Motion11.cmd) | Стенд распознавания манёвра. Сценарии blind, confirmed и conflict. |
| [Run-Motion11C.cmd](lab/Run-Motion11C.cmd) | Запуск Motion 11 с фиксированным конфликтом. |
| [Run-Pointer-Test.cmd](lab/Run-Pointer-Test.cmd) | Разовое перемещение курсора после подтверждения в терминале. |

### Сборка · 11

| Сценарий | Назначение |
| --- | --- |
| [build-capture.cmd](build/build-capture.cmd) | Профиль захвата окна. |
| [build-click.cmd](build/build-click.cmd) | Профиль кликов. |
| [build-command.cmd](build/build-command.cmd) | Консольный клиент Command. |
| [build-hover.cmd](build/build-hover.cmd) | Профиль наведения. |
| [build-hud-recorder.cmd](build/build-hud-recorder.cmd) | Сначала Capture, затем самописец HUD. |
| [build-mouse.cmd](build/build-mouse.cmd) | Сервер Mouse и консоль Diagnostics. |
| [build-navigator.cmd](build/build-navigator.cmd) | Навигация и копирование трёх файлов данных. |
| [build-observe.cmd](build/build-observe.cmd) | Служба наблюдения для Flight и Старшей. |
| [build-pilot.cmd](build/build-pilot.cmd) | DirectPilot с боевым исполнителем. |
| [build-pointer.cmd](build/build-pointer.cmd) | Профиль перемещения курсора. |
| [build.cmd](build/build.cmd) | Базовый EveOS и CaptureCheck. |

### Автономные тесты · 6

| Сценарий | Назначение |
| --- | --- |
| [test-control.cmd](tests/test-control.cmd) | Право ввода, отзыв и захват управления на симуляторе. |
| [test-drone.cmd](tests/test-drone.cmd) | Распознавание дронов и проверка рефлекса. Четыре цветовых образца лежат в [tests/fixtures/drones](../tests/fixtures/drones/). |
| [test-hud-recorder.cmd](tests/test-hud-recorder.cmd) | Самописец HUD. |
| [test-navigator.cmd](tests/test-navigator.cmd) | Маршруты и навигационные данные. |
| [test-telemetry.cmd](tests/test-telemetry.cmd) | Приборы, события, профиль и Huge HUD. |
| [test.cmd](tests/test.cmd) | Базовая сборка и Smoke. |

### Инженерные сессии · 2

| Сценарий | Назначение |
| --- | --- |
| [Resume-EveOS-Flight-Test.cmd](engineering/Resume-EveOS-Flight-Test.cmd) | Инженерный диалог сравнения с Flight, диагностика включена. |
| [Resume-EveOS.cmd](engineering/Resume-EveOS.cmd) | Инженерный диалог из корня проекта с профилем Mouse. |

### Исследования · 2

| Сценарий | Назначение |
| --- | --- |
| [Research-Replay.cmd](research/Research-Replay.cmd) | Сборка ReplayPixels, тест и повтор сохранённых данных. |
| [Research.cmd](research/Research.cmd) | Отчёт Python по локальным журналам за выбранный период. Параметры описаны в [инструкции](../research/README.md). |

## Обслуживание Starter

Сборка использует локальный .NET Framework x64 и WPF. Внешние пакеты не нужны. После правки исходников выполни из корня проекта одну из команд. Уже открытое окно продолжает работать со старой версией до повторного запуска.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Starter\Build.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Starter\Build.ps1 -Preview -Smoke
```

[Build.ps1](../tools/Starter/Build.ps1) проверяет каталог, привязки окна и команды до замены EXE. `-Preview` сохраняет два снимка окна в `bin`. `-Smoke` дополнительно проверяет запуск Start, Resume, Shadow и HUD без полёта и диалога. Для этого нужны локальный Codex, установленный профиль и собранные модули.

При добавлении сценария сохрани `.cmd` в соответствующий раздел. Определи рабочую папку относительно `%~dp0`. Добавь допустимые параметры в [Catalog.cs](../tools/Starter/Catalog.cs) и обнови таблицу. [Starter.cs](../tools/Starter/Starter.cs) отвечает за запуск, [Starter.xaml](../tools/Starter/Starter.xaml) за внешний вид. Произвольный ввод из поиска в командную строку не передаётся. Подробные параметры сценариев по-прежнему доступны через CLI.
