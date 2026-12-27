# Навыки Малой

**Единственный источник актуального текста каждого навыка — `pilot/skills/<имя>/SKILL.md` в этом проекте.** Здесь можно править навыки в редакторе. После сохранения пересборка и отдельная публикация не нужны.

| Задача | Файл |
| --- | --- |
| Перелёт, стыковка, Safe Spot | [eve-flight](eve-flight/SKILL.md) |
| Оценка обстановки и угроз, выбор рефлекса | [eve-logic](eve-logic/SKILL.md) |
| Паспорт корабля в доке и сверка с HUD перед боем | [eve-ship-calibration](eve-ship-calibration/SKILL.md) |
| Ракетный крейсер: запас капы на варп, дистанция, залп пяти пусковых | [eve-cruiser-flight](eve-cruiser-flight/SKILL.md) |
| Осторожная разведка и PvE в лоусеке, Local и отход | [eve-low-sec](eve-low-sec/SKILL.md) |
| Захват цели на Astero с инжектором, скрамблер и сетка | [eve-astero-hunter](eve-astero-hunter/SKILL.md) |
| Боевая дистанция, манёвр и отход | [eve-combat-tactics](eve-combat-tactics/SKILL.md) |
| [Ручной полёт без MWD](../../docs/MANUAL-FLIGHT.md), старт, тактическая сетка и остановка | [eve-spatial-maneuver](eve-spatial-maneuver/SKILL.md#старт-и-поворот) |
| Astero и управление дронами | [eve-astero-drones](eve-astero-drones/SKILL.md) |
| Разведка на Buzzard и пробы | [eve-buzzard-scout](eve-buzzard-scout/SKILL.md) |
| Направленный подскан | [eve-dscan](eve-dscan/SKILL.md) |
| Взлом контейнеров | [eve-relic-hacking](eve-relic-hacking/SKILL.md) |
| Разметка колонок Overview | [eve-overview-calibration](eve-overview-calibration/SKILL.md) |
| Свободные очки навыков | [eve-training-sp](eve-training-sp/SKILL.md) |

## Как Малая получает изменения

- **DirectPilot** читает актуальный файл через `eveos_skills.read_skill`. После правки нужно перечитать навык, чтобы прежний текст в диалоге не ввёл пилота в заблуждение. `update_skill` и `create_skill` записывают сюда же.
- **Старшая** использует логический путь `skills/<имя>/SKILL.md`. Её правки попадают в тот же файл. Оба редактора проверяют версию, прочитанную перед записью.
- **Flight** получает снимки выбранных навыков при подготовке поручения. Правка применяется к следующему поручению с этим навыком. Снимки в `bin/skill-revisions` служат для проверки содержимого во время задания. Если исходник пропал, новая миссия не получает старую копию.

## Добавление и проверка

Имя каталога и поле `name` должны совпадать. Используй префикс `eve-`, строчные латинские буквы, цифры и одиночные дефисы. Имя целиком до 64 символов. Нужны заголовок YAML с `name` и `description`, непустое тело Markdown и кодировка UTF-8. Лимит файла — 64 КиБ.

Доступ определяют [права](../../pilot-control/09-PERMISSIONS.md). Фактический список возвращает `list_skills`. Добавляя новый приём, обнови таблицу выше и [карту знаний](../../docs/KNOWLEDGE.md). Системная роль хранится [отдельно](../../pilot-control/prompts/pilot.md).

Из корня проекта проверь библиотеку и обе точки запуска без обращения к игре.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-PilotKnowledge.ps1
.\cmd_runners\pilot\Start-Astra-Mouse.cmd --debug check
.\cmd_runners\pilot\Resume-Astra-Mouse.cmd --debug check
```
