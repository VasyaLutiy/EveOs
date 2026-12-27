# EveOS v0.1.15 · Combat для Astra Light

Здесь описаны одиночные команды `shortcut` и назначение клавиш. [Ручной полёт Малой](MANUAL-FLIGHT.md) на Huge проверен через `press_key` без MWD. Автоматический выбор манёвра описан в [Combat Reflex](../arcs/combat-reflexes/README.md), запись предложений без ввода — в [Combat Shadow](../COMBAT-SHADOW.md).

[Справочник · Input Guard](SYSTEMS.md#input-guard) · [Запуск](../README.md#запуск) · [Разбор отказов](INPUT-GUARD.md) · [Управление модулями](TELEMETRY.md)

[Интерфейс MCP](../MCP.md) · [Проверки](archive/CHECKLIST.md) · [Список в коде](../src/Input/CombatProfile.cs)

## Как подключить

В EveElite закрой прежнюю CLI через `/exit` и выбери `.\Start-Astra-Mouse.cmd --debug` для нового чата или `.\Resume-Astra-Mouse.cmd --debug` для исходной беседы. Без `--debug` доступ к клавишам такой же. Для проверки параметров без открытия чата используй `.\Resume-Astra-Mouse.cmd --debug check`. В аргументах должен быть `--combat`. Инженерная сессия через `Resume-EveOS.cmd` и базовый файл конфигурации проекта сохраняют прежний набор разрешений.

Вызови `eveos_mouse.get_window`. Ожидаются `pressEnabled=true`, объект `combat` и инструмент `shortcut`. С `--focus` доступен также `focus_game`. В этом профиле работают 27 назначений Combat, а также прежние F12 и Alt+C. Для 22 команд Combat доступен вариант с одним ЛКМ. Флаг `--combat` требует `--mouse --press`. Автоматического ввода при запуске нет.

## Что проверить перед использованием

Список построен по разделу [Combat в справочнике EVE University](https://wiki.eveuniversity.org/Keyboard_controls#Combat). В нём указана версия Havoc 21.06. Привязки игрока могут отличаться. EveOS не читает настройки EVE, поэтому `combat.clientBindingsVerified=false`. Сверь нужные назначения с экраном настроек клиента. За пределами Combat остаются разделы Modules, Navigation и другие.

Перед вводом проверь активность клиента, видимую цель и отсутствие текстового фокуса в чате, поиске или другом поле. EveOS проверяет окно и геометрию. Он не определяет фокус конкретного элемента внутри игры. При сомнении не нажимай клавиши.

## Один вызов shortcut

1. Получи свежий `screenshot` или [focus_game](../MCP.md#focus_game). Используй его `sessionId` и `frameId` как `sourceFrameId`. Выбери новый `operationId`. Между снимком и жестом не вызывай `get_cursor`, он заменяет источник.
2. Передай `command` из `get_window.combat.bindings`. Без координат выполняется одно нажатие с отпусканием. Допустим `holdMs` от 10 до 3000 мс, обычно 50 мс. Пауза перед кадром по умолчанию 650 мс.
3. Для варианта с кликом проверь имя в `combat.clickCommands` и передай одновременно `x` и `y` в пикселях клиента внутри исходного снимка. Курсор переместится к точке, затем EveOS удержит назначенные клавиши во время одного ЛКМ и отпустит их в обратном порядке. По умолчанию `modifierLeadMs=20`, `modifierTailMs=100`. В fast пауза перед кадром составляет 350 мс. Для такого вызова `holdMs` не используется.
4. Оба варианта принимают `waitAfterMs`, `regions`, `format` и возвращают снимок. Проверь `command`, `key` или `modifier`, `releaseSucceeded`, счётчики и фактический результат на изображении. Статус `captured` означает получение кадра. При ошибке остановись без повтора.

Примеры аргументов **для симулятора**. Идентификаторы и координаты условны. Для каждого вызова нужен свой исходный снимок.

```json
{"sessionId":"demo","sourceFrameId":1,"operationId":"example-1","command":"directional_scan"}
```

```json
{"sessionId":"demo","sourceFrameId":3,"operationId":"example-2","command":"unlock_target","x":850,"y":430}
```

Если удобнее передать сами клавиши, используй `press_key.key` из `get_window.allowedKeys` или `click` с `kind="left"` и `modifier` из `get_window.allowedClickModifiers`. У обычного `click` сохранилась прежняя пауза после ЛКМ в 0 мс. Для проверенного в Inventory Ctrl + ЛКМ задай `modifierTailMs=100` явно. Один из этих способов заменяет вызов `shortcut`. Не отправляй их подряд для одной операции.

## Справочник по умолчанию

Названия в каждой строке соответствуют клавишам по порядку. Столбец ЛКМ обозначает поддерживаемый жест EveOS. Действие внутри клиента зависит от текущего контекста.

| Команда для `shortcut` | Клавиши | ЛКМ |
|---|---|---|
| `align`, `approach`, `orbit`, `keep_at_range` | A, Q, W, E | Да |
| `warp`, `dock_jump_activate` | S, D | Да |
| `lock_target`, `unlock_target` | Ctrl, Ctrl+Shift | Да |
| `select`, `look_at`, `show_info`, `track` | Shift, Alt, T, C | Да |
| `directional_scan` | V | Да |
| `refresh_probes`, `toggle_auto_tracking` | B, Shift+C | Нет |
| `defense_mode`, `sharpshooter_mode`, `propulsion_mode` | Shift+1, Shift+2, Shift+3 | Нет |
| `tag_1`, `tag_2`, `tag_3` | 1, 2, 3 | Да |
| `tag_a`, `tag_b`, `tag_c` | 4, 5, 6 | Да |
| `tag_sequence_123`, `tag_sequence_abc`, `tag_sequence_xyz` | 7, 8, 9 | Да |

## Переназначения

Одиннадцать записей по умолчанию имеют значение `null`. Они не попадают в список исполнимых команд. Это `decrease_probe_range`, `increase_probe_range`, `open_location_menu`, `tag_x`, `tag_y`, `tag_z`, `tag_sequence_1_to_9`, `tag_sequence_a_to_i`, `toggle_lock_target`, `unlock_all_targets` и `untag`.

Локальная настройка запуска `--combat-bind=имя:клавиша` задаёт соответствие для уже настроенного в клиенте действия. Например, если в самом клиенте `tag_x` назначена Z, передай `--combat-bind=tag_x:Z`. Чтобы выключить назначение, передай `--combat-bind=tag_x:none`. Это параметры запуска сервера. Через MCP переназначать привязки нельзя.

В [Resume-Astra-Mouse.cmd](../cmd_runners/pilot/Resume-Astra-Mouse.cmd) дополнительные аргументы ставятся в строку с `COMBAT_ARG` после `'--combat'`, каждый в одинарных кавычках через запятую. Проверь результат через `check` перед возобновлением. Пример фрагмента для локальной настройки

```bat
if not defined EVEOS_THREAD set "COMBAT_ARG=,'--combat','--focus','--combat-bind=tag_x:Z'"
```

Поддерживаются заглавные A–Z, 0–9, F1–F12, Ctrl, Shift, Alt, Ctrl+Shift и один модификатор с буквой, цифрой или функциональной клавишей. Alt+F4 здесь исключена, единственное разрешение на неё — [привязка сетки](../pilot-control/PILOT-PROFILE.md#привязки-других-модулей). Повтор одной команды в настройке и совпадающие назначения внутри Combat отклоняются при запуске. Опция `none` отключает назначение в каталоге Combat. Явные разрешения вне Combat, в том числе F12, Alt+C и Ctrl для ЛКМ, сохраняются.

## Проверка без игры

`.\cmd_runners\tests\test.cmd` проверяет все назначения по stdio в `EveOS.MouseDemo.exe --simulate --combat --debug` с виртуальным вводом и синтетическими изображениями. Тесты охватывают прерывание между нажатиями, отказ отпускания каждой клавиши, потерю фокуса, смену источника и повтор операции. Для игрового клиента сначала проверь `get_window.combat` и сопоставь нужные строки с настоящими настройками. На v0.1.15 игровые команды Combat в EVE пока не испытывались.
