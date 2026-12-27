# Где живут знания Малой

[Бортовой справочник](SYSTEMS.md) · [Карта документации](README.md) · [Архив](archive/README.md) · [План Combat Reflex](../arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md)

## Что менять

| Вопрос | Источник | Как Малая получает изменения |
| --- | --- | --- |
| Как оценивать изменившуюся ситуацию и выбирать действие | [Общая роль пилота](../pilot-control/prompts/pilot.md) | Flight читает её при создании задания. Для прямого диалога опубликуй её вместе с [инструкцией CLI](../pilot-control/direct.md) |
| Как читать и обновлять навыки в прямом диалоге | [Инструкция CLI](../pilot-control/direct.md) | Вместе с ролью образует `%USERPROFILE%\EveElite\AGENTS.md`. Это собранный файл |
| Как ставить и завершать поручение через Старшую | [Роли Flight](../pilot-control/prompts/README.md) | [Состав промптов](../src/Flight/Pilot/Prompts.cs) зависит от режима. Контрольный `/flight` предназначен для навигации |
| Как выполнить практический приём | [Навыки Малой](../pilot/skills/README.md) | DirectPilot вызывает `eveos_skills.read_skill` по имени. В Flight полный текст назначенных навыков передаётся с приказом |
| Какие действия разрешены и как их вызвать | [Профиль](../pilot-control/pilot.yaml), [права](../pilot-control/permissions.json), [каталог MCP](../MCP.md) и текущий `tools/list` | Проверяется при запуске и перед действием. Текст навыка не выдаёт дополнительных прав |
| Как исполнитель отслеживает контакт и выполняет команду | [Рефлексы C#](../src/Reflexes/) | Изменения кода и описаний MCP требуют соответствующей сборки и новой сессии |

## Карта способностей

Имена методов даны для DirectPilot. Для конкретного профиля проверь наличие метода и его ограничения. В Flight у доступных методов пилота есть префикс `eveos_`.

| Решение или действие | Практический навык | Инструменты и инженерный справочник |
| --- | --- | --- |
| Андок, перелёт, возвращение, док | `eve-flight` | [navigator](GHOST-HIGHWAY.md), `shortcut` |
| Расстояния, создание Safe Spot, подтверждение закладки | `eve-flight` хранит процедуру. Разведка и подскан ссылаются на неё | [celestial](CELESTIAL.md), [atlas](ATLAS.md), `type_bookmark` |
| Разведка, пробы и цепочка переходов | `eve-buzzard-scout`. Дополнительная техника проб в локальном `eve-probe-drag` | [wormhole_chain](NAVIGATOR.md), [Ghost Highway](GHOST-HIGHWAY.md), `drag` |
| Направленный подскан | `eve-dscan` | [dscan](DSCAN.md) |
| Взлом | `eve-relic-hacking` | [hacking_vision](HACKING.md), `click` |
| Риск, приоритет угроз и пересмотр решения | `eve-logic` | [Профиль оценки угроз](../src/Core/TargetSelectionPolicy.cs), `screenshot` и доступная телеметрия |
| Новый корабль или фит, сверка HP и скорости перед боем | `eve-ship-calibration` | `screenshot`, `hover`, [закон дуг HUD](TELEMETRY.md) |
| Полёт и бой на Caracal и сходных крейсерах, запас капы, залп раздельных пусковых | `eve-cruiser-flight` | `screenshot`, `click`, [navigator](GHOST-HIGHWAY.md) |
| Разведка и PvE в лоусеке, Local и Guests, отход | `eve-low-sec` | [dscan](DSCAN.md), [navigator](GHOST-HIGHWAY.md), `screenshot` |
| Захват цели на Astero с инжектором, дальности скрамблера и сетки | `eve-astero-hunter` | `screenshot`, `click` |
| Боевая дистанция | `eve-combat-tactics` | [combat_reflex и combat_reflex_async](../arcs/architecture-2/DIRECT-PILOT.md). На Huge доступно только [наблюдение](../COMBAT-SHADOW.md) при подключённом Shadow |
| [Ручной полёт без MWD](MANUAL-FLIGHT.md) | [Роль](../pilot-control/prompts/pilot.md) задаёт проверки до манёвра, [eve-spatial-maneuver](../pilot/skills/eve-spatial-maneuver/SKILL.md#старт-и-поворот) описывает траекторию | `get_window.manualFlight`, `ownSpeedDisplay` на снимке, `press_key`. Для разрешённого старта с места — `click` |
| Дроны и проверка перед варпом | `eve-astero-drones` | [drone](DRONE.md) |
| Щит, модули и состояние корабля | Общая роль и профиль текущего корабля | [ship_telemetry](TELEMETRY.md), `press_key` |
| Разметка Overview | `eve-overview-calibration` | `screenshot`, [профили захвата](PROFILES.md). Настройка отдельно от боя |
| Ввод, фокус и остановка | Общая роль, [схемы инструментов](../src/MCP/Tools.cs) | [Input Guard](INPUT-GUARD.md), [диагностика](DEBUG.md) |
| Проверки скорости реакции и запись HUD | Инженерные процедуры | [reaction_test](../arcs/architecture-2/a2-08/ar-00/REACTION-01.md), [самописец](HUD-RECORDER.md) |
| Свободные очки навыков | `eve-training-sp` | Только в пределах отдельного поручения |
| Обучение Малой | [Правила CLI](../pilot-control/direct.md) | [EveOS Skills](../src/Flight/Senior/TrainingServer.cs), `list_skills`, `read_skill`, `create_skill`, `update_skill` |

## Версии и копии

- [Библиотека проекта](../pilot/skills/README.md) — единственный источник навыков Малой. Каждый файл `pilot/skills/<имя>/SKILL.md` можно редактировать напрямую. Отдельная публикация навыка не нужна. [EveOS Skills](../src/Flight/Senior/TrainingServer.cs) и [Старшая](../src/Flight/Senior/SeniorFiles.cs) читают и меняют этот же файл.
- В DirectPilot получи `revision` через `read_skill`, сохрани изменённое тело без YAML через `update_skill` и перечитай. Если версия изменилась, сначала совмести правки. SHA-256 вычисляется по текущему содержимому.
- [Flight](../src/Flight/Pilot/SkillLibrary.cs) фиксирует выбранные тексты на время поручения. Снимки в `bin/skill-revisions` не участвуют в выборе текущего текста. При отсутствии исходника загрузка навыка отклоняется.
- С переходом на EveOS Skills 1.1.0 прежние версии в `%USERPROFILE%\EveElite\skills` и указатели `%LOCALAPPDATA%\EveOS\Senior\skill-pins` оставлены для истории. Обновлять их не нужно.
- `%USERPROFILE%\.codex\skills` — отдельный каталог Codex. `eve-corax` и `eve-cruz` помогают с разбором и планированием, `eve-probe-drag` содержит приёмы сканирования и ссылки на справочники. Копия `eve-overview-calibration` сверяется с файлом проекта. Расхождение сообщает проверка ниже.
- `docs` содержит инженерные справочники. Их содержимое не подставляется автоматически в системный промпт. В [архиве](archive/README.md) зафиксированы предыдущие версии требований, инциденты и тесты.

## Публикация и проверка

Из корня EveOS-Clean. Публикация нужна только после изменения общей роли или части CLI. Она сравнивает контрольную сумму с предыдущей публикацией, останавливается при посторонней правке и сохраняет старый файл рядом с новым.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\PilotKnowledge.ps1 -Publish
```

Проверка без обращения к игре и модели доступна отдельно. Она сверяет установленную роль с исходниками, пути обёрток, шаблоны, структуру библиотеки, контрольные суммы и ссылки на навыки. Вторая и третья команды проверяют конфигурации лаунчеров.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-PilotKnowledge.ps1
.\cmd_runners\pilot\Start-Astra-Mouse.cmd --debug check
.\cmd_runners\pilot\Resume-Astra-Mouse.cmd --debug check
```

При обычном запуске DirectPilot v4 подключены Mouse, Navigator, Skills и пассивный Shadow. При Resume по умолчанию подключены первые три сервера. Оба пути используют EveElite. Прежний диалог может сохранить историю. Работающий процесс не подменяется. Проверка каталога не подтверждает самостоятельное решение LLM в полёте.
