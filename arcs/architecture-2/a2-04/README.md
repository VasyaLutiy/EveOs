# A2-04 · рабочий код Combat Reflex

[Арка](../README.md) · [План](../CHECKLIST.md) · [Устройство рефлекса](../../combat-reflexes/README.md) · [Контрольная точка A2-03](../a2-03/README.md)

**23 декабря 2026 года.** Flight собирается из 74 исходников в `src` и `pilot-control`, затем загружает 22 файла из `assets/combat`. Изолированная сборка и прогрев выполнены в новом каталоге без `arcs`. Рабочая служба и игровой клиент для проверки не запускались.

## Что изменилось

Все семь файлов перенесены из `arcs/combat-reflexes/movement` в [src/Reflexes/Combat](../../../src/Reflexes/Combat/). SHA-256 каждого файла совпал с [A2-03](../a2-03/inputs.sha256). В архиве остались стенды, записи и отчёты.

| Задача | Файлы |
|---|---|
| Передача права управления и исполнение | [CombatMission](../../../src/Reflexes/Combat/CombatMission.cs), [CombatExecutor](../../../src/Reflexes/Combat/CombatExecutor.cs) |
| Решение и выбор цели | [CombatReflex](../../../src/Reflexes/Combat/CombatReflex.cs), [PveManeuver](../../../src/Reflexes/Combat/PveManeuver.cs) |
| Восприятие | [CombatVision](../../../src/Reflexes/Combat/CombatVision.cs), [CombatNumbers](../../../src/Reflexes/Combat/CombatNumbers.cs), [CombatRegions](../../../src/Reflexes/Combat/CombatRegions.cs) |

Обновлены пути в [восьми сценариях](../AUDIT.md#combat-reflex-как-первый-кандидат), включая относительный путь для запуска из movement. Списки источников оставлены явными. Сверка [карты потребителей](consumers.csv) с A2-02 после нормализации семи путей дала одинаковые 1 204 связи. [Точки сборки](targets.csv), символы препроцессора и имена EXE сохранились.

В [EveOS.csproj](../../../src/EveOS.csproj) исключён только подкаталог `Reflexes/Combat`. Он требует кода управляемой миссии и отдельных флагов. Обычный SDK-проект иначе рекурсивно включил бы новые файлы. [Inventory.ps1](../Inventory.ps1) учитывает исключение. У SDK-проекта осталось 25 исходников по статическому анализу. .NET 10 SDK не установлен, поэтому фактическая проверка относится к CMD и .NET Framework.

## Проверки

[Результаты](results.csv) · [Наборы Combat](execution.txt) · [Хеши входов](inputs.sha256) · [Реестр ресурсов](resources.csv)

| Проверка | Результат |
|---|---|
| Чистая сборка | 46 из 46 команд, семь из семи автономных наборов, 74 из 74 ресурсов |
| Контроллер и исполнитель | 150 проверок контроллера и 22 группы исполнения. В A2-03 была 21 группа |
| Перехват между мышкой и клавишей | Новый [TakeoverAfterClick](../../combat-reflexes/movement/CombatExecutionTests.cs) останавливает разрешение после `selected_E`. Исполнитель возвращает `revoked`, канал теряет актуальность. В журнале только `button.down1,button.up1` |
| Устаревание измерения | PostInput проверяет разрыв более 500 мс и опоздание анализа. Результаты `stale` и `invalid_capture`, повторного нажатия нет |
| Изолированный распознаватель | 12 строк NPC и три манёвра совпали с [эталоном](../a2-03/recognition.txt). Все 22 отсутствующих ресурса по отдельности остановили холодный прогрев |
| Повтор движения | [replay.py](../../combat-reflexes/movement/replay.py) дал побайтово одинаковые example.jsonl, example-results.jsonl и station.csv с EXE до и после переноса. Сравнивались два свежих повтора. В исторической версии example-results.jsonl ещё нет поля modeConfirmed |
| Шина событий | Все шесть вариантов [rehearsal.py](../../combat-reflexes/observer/field-20261222-132555-700/rehearsal.py) прошли. В архивном сборщике параметры /main и /out теперь идут перед исходниками, независимо от длины списка файлов Flight |

Дополнительный сценарий `belt-no-source` внутри replay.py условный. Журнала `bus-20261222-190415-648.jsonl` в копии нет, эта ветка не выполнялась. Отказ по времени проверялся автономными тестами. Полётная регрессия остаётся на A2-06.

## Повтор без игры

Из корня EveOS в Windows PowerShell

~~~powershell
$arc = '.\arcs\architecture-2'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$arc\Test-FlightBuild.ps1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$arc\Baseline.ps1"
# Используй Scratch из вывода Baseline.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$arc\Test-CombatAssets.ps1" -BuildRoot '<Scratch>'
~~~

[Test-FlightBuild.ps1](../Test-FlightBuild.ps1) получает параметры компиляции из рабочей команды Flight и копирует только исходники цели и эталоны. Временная программа вызывает `WarmAssets` в собранном EXE без запуска его точки входа. Эта проверка охватывает сборку и прогрев. Для реальной службы дополнительно нужны профиль, конфигурация, промпты и вспомогательные программы.

Для отката переноса верни семь файлов в movement вместе со старыми путями восьми сценариев и версией карты SDK. Сверь хеши и тесты с A2-03. Расположение `assets/combat` сохраняется.
