# EveOS Starter

Открой **`EveOS.Starter.exe`** в корне проекта. Восемь разделов соответствуют подкаталогам здесь. Окно использует существующие 39 скриптов. Поиск по названию, файлу или флагу доступен через Ctrl+F.

## Испытание PR

1. В **Пилот → Испытание PR** сверь номер PR и короткий коммит. Наведи курсор на заголовок, чтобы увидеть полный SHA. Если версию подготовили при открытом окне, нажми **Обновить**.
2. Нажми **Доставить и проверить**. Для уже доставленной версии кнопка называется **Проверить версию**. Starter собирает отдельную копию из закреплённого коммита и сверяет пути DirectPilot, Shadow, Skills и Navigator в конфигурации MCP. Наведение на имя EXE показывает полный путь.
3. После подтверждения нажми **Запустить PR**. Starter повторит проверку и откроет новый чат из проверенного каталога. При замене файлов, смене версии или неудачной сборке запуск остановится. **Собрать заново** создаёт отдельный каталог.

**Новая сессия**, **Продолжить сессию** и **Сборка → DirectPilot** работают с основной копией проекта. Уже открытый чат версию не меняет. Подтверждение сборки не означает приёмки поведения пилота.

### Подготовка инженером

Доставляй только проверенный код. В основной папке нужны Git, локальный коммит, кэш OCR и эталоны Huge. Введи номер PR и SHA проверенного коммита в [Prepare-FlightTest.ps1](../tools/Starter/Prepare-FlightTest.ps1) через параметры `-PullRequest` и `-Commit`. При работе из другой копии задай `-Root` с путём к папке оператора. Скрипт сверяет коммит с вершиной PR на EveOs, затем записывает номер и SHA в `.local/flight-test/candidate.txt`. После обновления PR подготовь новую версию явно. В GUI нет скачивания и автоматического запуска новых коммитов.

Для стенда доступны `EveOS.Starter.exe --deliver` и `--verify-delivery`. Они выполняют те же действия без открытия чата. Доставка создаёт новый каталог в `.local/flight-test`. Файл `ready.txt` хранит версию, каталог и SHA-256 каждого файла. Проверка вызывает `Start-Astra-Mouse.cmd --debug check` из этого каталога. В первой версии поддержан новый чат с DirectPilot и асинхронным Shadow. Resume остаётся локальным.

## Как запустить Малую

1. Выбери **Пилот → Новая сессия → Обычный полёт**. Если нужна история закреплённой беседы, выбери **Продолжить сессию**.
2. Внизу показана команда запуска. Кнопка справа от команды копирует её для PowerShell. При наведении на **Проверить** видна отдельная команда проверки.
3. **Проверить** для DirectPilot сверяет конфигурацию без открытия чата. **Запустить** открывает интерактивный терминал Codex. Закрытие Starter оставляет терминал работающим. Заверши диалог через `/exit` после освобождения управления.

Сборки, записи и проверки с пометкой «Вывод в Starter» показывают результат и код ошибки в нижней панели. Быстрые ссылки только выбирают сценарий. Кнопки доступа к папкам открывают проект и `%LOCALAPPDATA%\EveOS\Logs`.

**Границы режимов.** Команды DirectPilot используют локальные MCP и существующие разрешения. Профиль Shadow 03 ограничивает движения. Режим Motion 11D-2 использует Huge HUD. Для Huge активный боевой рефлекс пока недоступен. Режим Flight через App Server проверяет версию CLI отдельно, см. [текущий статус](../AGENTS.md).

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
| [Resume-Astra-Mouse.cmd](pilot/Resume-Astra-Mouse.cmd) | Исходная беседа Малой. Поддерживает отладку и разовые испытания Combat15, Combat120, PvE120 с опциональным MWD. |
| [Start-Astra-Mouse.cmd](pilot/Start-Astra-Mouse.cmd) | Новая сессия в EveElite. Включает диагностику и передаёт параметры общему лаунчеру Resume. Режимы по выбору — обычный, Shadow 03 или Motion 11D-2. |

### Службы и тренажёр · 3

| Сценарий | Назначение |
| --- | --- |
| [Run-Flight.cmd](flight/Run-Flight.cmd) | Сборка управляемого Flight. Проверка разрешений и канала, Command, первый полёт через Telegram. Возможен реальный ввод. |
| [Run-Pilot.cmd](flight/Run-Pilot.cmd) | Виртуальная панель DOCK и UNDOCK. Офлайн-тест, проверка CLI, сценарии с моделью. |
| [Run-Senior.cmd](flight/Run-Senior.cmd) | Старшая, привязка и запуск Telegram, проверка ролей, сборка редактора навыков. |

### Наблюдение · 3

| Сценарий | Назначение |
| --- | --- |
| [Diagnostics.cmd](observe/Diagnostics.cmd) | Сводка последнего запуска, конкретный runId или последние 20 ошибок через `errors`. |
| [Start-Combat-Shadow.cmd](observe/Start-Combat-Shadow.cmd) | Пассивное наблюдение через MCP. Обычный или Motion. Длительность 1–300 с. |
| [Start-HUD-Recorder.cmd](observe/Start-HUD-Recorder.cmd) | Запись приборов через MCP Capture. Длительность 1–3600 с. По умолчанию 120 с. |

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
