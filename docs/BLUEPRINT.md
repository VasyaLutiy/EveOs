# Чертёж боя

Правила боя пишет модель до вылета. Она отдаёт чертёж, файл JSON. Код его проверяет и исполняет. Чисел и правил для конкретного корабля, оружия или врага в коде нет. Задача — [#119](https://github.com/VasyaLutiy/EveOs/issues/119).

| Часть | Что делает | Код |
| --- | --- | --- |
| Формат | Закрытый список сигналов и действий, лишнее поле — отказ | [Blueprint.cs](../src/Reflexes/Combat/Blueprint.cs) |
| Проверка | Сверяет чертёж с паспортом корабля, называет все ошибки сразу | [BlueprintCheck.cs](../src/Reflexes/Combat/BlueprintCheck.cs) |
| Глаза | Из одного кадра получает числа. Что не прочитано, остаётся пустым | [BlueprintSight.cs](../src/Reflexes/Combat/BlueprintSight.cs) |
| Исполнитель | Таблица «условия → действие», про EVE не знает | [RuleTable.cs](../src/Reflexes/RuleTable.cs) |

Примеры: [Astero](blueprints/astero.json) и [Caracal](blueprints/caracal.json), рядом их паспорта `*.ship.json`. Незаполненный паспорт — [ship-passport.template.json](ship-passport.template.json).

## Правило

- `when` — все условия вместе. Непрочитанный сигнал делает условие ложным.
- `hold_s` — сколько условия должны держаться без перерыва. `cooldown_s` — пауза до следующего срабатывания, не меньше 1 с.
- `action` — `order_maneuver`, `module_on`, `module_off` с `module` (`mwd_or_ab`, `scrambler`, `web`) или `alert` с `text`.
- За один кадр действует первое подходящее правило сверху.

Сигналы: `target_distance_m`, `target_closing_mps`, `target_velocity_mps`, `own_speed_mps`, `shield_pct` (выше 22), `shield_time_left_s`, `capacitor_pct` (выше 54), `seconds_since_order`, `order_active`, `mwd_or_ab_active`, `scrambler_active`, `web_active`, `nearer_enemy`, `enemies_in_overview` (только «не меньше»).

Дистанцию орбиты задаёт клиент. Поэтому в `preflight` есть шаг с `setting` и `metres`, а рефлекс читает дистанцию из подписи на HUD. Значение вне коридора останавливает манёвр.

Исполнитель делает по одному жесту и не повторяет неподтверждённый вслепую. Не раньше чем через 5 с и после `cooldown_s` он решает заново по свежему кадру.

## Команды

Файлы лежат локально: `.local\ships\<имя>.json` и `.local\blueprints\<имя>.json`. В репозиторий их не добавляй.

```powershell
# Проверить чертёж и показать его словами
.\cmd_runners\observe\Watch-Blueprint.cmd --ship current --blueprint current --check
# Советы без ввода: в игре или по записи
.\cmd_runners\observe\Watch-Blueprint.cmd --ship current --blueprint current --seconds 300
.\cmd_runners\observe\Watch-Blueprint.cmd --ship current --blueprint current --replay <папка записи> [--assume]
# Показ: рефлекс минуту летит сам
.\cmd_runners\flight\Show-Reflex.cmd --ship current --blueprint current --check
.\cmd_runners\flight\Show-Reflex.cmd --ship current --blueprint current
```

`--assume` считает каждый совет выполненным.

## Показ

27 декабря 2026 оператор разрешил один показ на живом клиенте. Разрешение встроено только в сборку `Show-Reflex.cmd`. DirectPilot, Flight и `combat_reflex_async` на живом клиенте остаются закрытыми, это проверяет [Test-ReflexShow.ps1](../arcs/architecture-2/a2-08/Test-ReflexShow.ps1).

Программа ждёт слово `SHOW` в своём окне, затем одного врага в Overview, его активную карточку и две секунды без движения мыши. Минута идёт с первого действия.

До первого нажатия мышь, кнопка, Esc, уход из окна EVE, второй враг или пропавшая цель только откладывают начало, до пяти минут. Закончить ожидание можно Ctrl+C в окне программы или Ctrl+Shift+F12.

После первого нажатия показ заканчивается, если:

- оператор двинул мышь, нажал её кнопку, Esc или Ctrl+Shift+F12, ушёл из окна EVE;
- цель пропала или активна другая, в Overview больше одного врага;
- сработало условие чертежа о щите или щит ниже 22 %, где он не читается;
- в клиенте дистанция орбиты вне коридора;
- прошло 60 с.

Один испорченный кадр показ не прерывает. Дистанция цели берётся из Overview, с карточки или из Selected Item: если карточка одна и активна, а враг один и выделен, хватает любого из трёх мест. Если щит не виден дольше 3 с, руки ждут. После Ctrl+Shift+F12 ввод остаётся на замке до «Снять блокировку после осмотра» в EveOS.Starter. Проще останавливать мышью.

Отчёт и кадры лежат в `.local\chase\show-<время>`, начинай с `report.txt`.
