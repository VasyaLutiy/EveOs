# Карта EveOS

[EveOS Starter и каталог команд](../cmd_runners/README.md) · [Исходники окна](../tools/Starter/) · [Конфигурация запуска Малой](../cmd_runners/pilot/Resume-Astra-Mouse.cmd)

[Главная](../README.md) · [Системы](SYSTEMS.md) · [Контракт MCP](../MCP.md) · [Остановка и перехват ввода](INPUT-GUARD.md)

**[Карта знаний Малой](KNOWLEDGE.md)** связывает каждую подсистему с навыком, инструментом и источником инструкций. [В архиве](archive/README.md) находятся ранние требования, история, испытания и разборы инцидентов.

| Раздел | Действующие справочники |
| --- | --- |
| Навигация | [Маршрут](GHOST-HIGHWAY.md), [цепочка WH](NAVIGATOR.md), [расчёты](CELESTIAL.md), [закладки](ATLAS.md) |
| Управление кораблём | [Ручной полёт](MANUAL-FLIGHT.md), [Клавиши и манёвры](COMBAT.md), [дроны](DRONE.md), [телеметрия](TELEMETRY.md) |
| Разведка и взлом | [D-Scan](DSCAN.md), [Hacking Vision](HACKING.md) |
| Диагностика | [Защита ввода](INPUT-GUARD.md), [профили кадров](PROFILES.md), [запись HUD](HUD-RECORDER.md), [ошибки](DEBUG.md) |

## Где менять поведение

| Задача | Документация | Код и настройки |
|---|---|---|
| Изменить правила выбора цели | [Профиль](../pilot-control/PILOT-PROFILE.md) и [границы настроек](../arcs/architecture-2/PILOT-BEHAVIOR.md) | [pilot.yaml](../pilot-control/pilot.yaml), [TargetSelector.cs](../src/Reflexes/Combat/TargetSelector.cs) |
| Проверить, что доступно Малой | [DirectPilot](../arcs/architecture-2/DIRECT-PILOT.md) и [права](../pilot-control/09-PERMISSIONS.md) | [Служба полёта](../src/Flight/), [права](../pilot-control/permissions.json), [промпты](../pilot-control/prompts/) |
| Проверить ручной курс и остановку | [Протокол полёта](MANUAL-FLIGHT.md#что-показал-полёт) и [журнал](DEBUG.md) | [Навык](../pilot/skills/eve-spatial-maneuver/SKILL.md), [контракт клавиш](../src/Input/PressKeyContract.cs) |
| Разобрать манёвр Combat Reflex | [Доступные режимы](../arcs/combat-reflexes/README.md) и [этап A2-08](../arcs/architecture-2/a2-08/README.md) | [Combat](../src/Reflexes/Combat/), [PveManeuver.cs](../src/Reflexes/Combat/PveManeuver.cs) |
| Изменить правила боя | [Чертёж боя](BLUEPRINT.md), [типы кораблей и тактики](SHIP-TACTICS.md), [проект инженера чертежей](../arcs/blueprint-engineer/README.md) | Чертёж в `.local\blueprints`, [Blueprint.cs](../src/Reflexes/Combat/Blueprint.cs), [RuleTable.cs](../src/Reflexes/RuleTable.cs) |
| Проверить распознавание Huge | [Combat Shadow](../COMBAT-SHADOW.md), [самописец](HUD-RECORDER.md) | [HUD](../src/Reflexes/HUD/), [Huge и Shadow](../arcs/architecture-2/a2-08/ar-00/huge-hud/), [калибровки](../telemetry/) |
| Изменить захват и ввод | [Профили захвата](PROFILES.md), [телеметрия](TELEMETRY.md) | [Vision](../src/Vision/), [Input](../src/Input/), [MCP](../src/MCP/) |
| Проверить маршрут | [Навигатор](NAVIGATOR.md), [атлас](ATLAS.md) | [Navigation](../src/Navigation/), [Atlas](../src/Atlas/), [данные](../navigator/) |

## Проверки без полёта

Запускай из корня проекта. [Инструкция по первой сборке](../README.md#первая-проверка-без-игры) описывает проверку пилота с Shadow.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\arcs\architecture-2\Resources.ps1
.\cmd_runners\tests\test-telemetry.cmd --profile
.\cmd_runners\tests\test-telemetry.cmd --huge
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\arcs\architecture-2\Test-DirectPilot.ps1
```

## Состав копии от 24 декабря 2026 года

Рабочие исходники находятся в [src](../src/), проверки в [tests](../tests/), утилиты в [tools](../tools/). Скрипты запуска оставлены в корне для совместимости с командными файлами. [План миссии](../pilot-control/01-PLAN.md), [решения проекта](../SESSION.md) и [история](archive/HISTORY.md) сохраняют контекст разработки.

В [arcs](../arcs/) находятся [лаборатория](../arcs/architecture-2/a2-08/ar-00/README.md), код Shadow, сценарии сборки и данные тестов. Эта папка нужна для работы. В [research](../research/) сохранены исследовательские скрипты. Шесть диагностических исходников из старого bin собраны отдельно в [research/probes](../research/probes/).

Копия самостоятельна для сборки и перечисленных проверок на этой машине. В bin оставлены входные данные OCR и три изображения для тестов D-Scan. Для очистки сборки сохрани каталоги `bin/motion-ocr` и `bin/dscan-field`. Личные настройки Codex, старые исполняемые файлы и кэши исключены.

Для воспроизведения старых полётов используй исходную папку EveOS рядом с этой копией. Ссылки на журналы и крупные таблицы ведут туда. Полные серии кадров остались в архиве исходного проекта.
