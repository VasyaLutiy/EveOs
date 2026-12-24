# EveOS · Памятка инженеру

Рабочая копия — `EveOS-Clean`. Соседняя `EveOS` хранит прежний проект и полные записи испытаний. EveOS — личная демонстрация управления интерфейсом через мультимодальную LLM. Приоритеты — надёжность, проверяемый результат и перехват оператором. ISK/час не учитываем. Платный прокси выключен.

## Где остановились · 24 декабря 2026

**Запуск** — `EveOS.Starter.exe` в корне. Все 39 скриптов перенесены в [cmd_runners](cmd_runners/README.md). Проверены 11 сборок и 6 тестовых скриптов. Новые сценарии регистрируй в [Catalog.cs](tools/Starter/Catalog.cs), затем пересобери GUI через [Build.ps1](tools/Starter/Build.ps1). При смене путей проверь обёртки EveElite и [чистую сборку](arcs/architecture-2/Test-CleanBuild.ps1).

**[A2-08 · Асинхронный Combat Reflex](arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md)**. Основной путь — обычный DirectPilot v3. Малая сама решает, как реагировать на внезапную угрозу. Тактика остаётся за LLM, удержание дистанции она может поручить C#. Не привязывай включение рефлекса к фразе оператора, локации или заранее заданному манёвру. Навигация независима от боевого цикла.

- **Проверено.** Обновлены роль и 10 навыков. На Demo прошли 145 проверок DirectPilot и 17 проверок async. В [11E-1](arcs/architecture-2/a2-08/MOTION-11E.md) записано 299 кадров без ввода. В 11E-2 Малая сама нажала Keep. Самостоятельное делегирование в полёте пока не подтверждено.
- **Ограничения.** На Huge доступно только наблюдение [combat_shadow_async](COMBAT-SHADOW.md). Активный `combat_reflex_async` стартует с одним выбранным NPC из каталога имён и `objective=band`. Во время работы `combat_busy` блокирует снимки и дронов. Отдельно Flight выдаёт `unsupported_cli` — ожидает 0.179.0, установлен 0.180.0.
- **Следующий шаг** — сопровождение цели без обязательного Name (§4 чек-листа). Учитывай Ship Type, захват, агрессию, дистанцию и Radial. По кадрам 6 и 8 в 11E-2 различай контакт Overview, выделение и адресата манёвра. Допускай расхождение дистанций и пропуски OCR при включённой тактической сетке. При сомнении в цели пропусти ввод, продолжай наблюдение.
- **Критерий стенда** — реальная LLM без подсказки делегирует дистанцию, параллельно проверяет щит, управляет дронами и отзывает задание. По журналу должны различаться доставка события, решение, запрос, отказ, ввод и подтверждённый эффект.

## Карта кода и источников

| Что меняем | Где смотреть |
| --- | --- |
| Поведение Малой | [Роль](pilot-control/prompts/pilot.md) + [прямой диалог](pilot-control/direct.md) → [PilotKnowledge.ps1](tools/PilotKnowledge.ps1) с `-Publish` → `%USERPROFILE%\EveElite\AGENTS.md`. Навыки правь только в [pilot/skills](pilot/skills/README.md). EveOS Skills и Старшая пишут туда же. Flight фиксирует снимок на поручение. |
| Доступ к инструментам | [Профиль](pilot-control/pilot.yaml), [права](pilot-control/permissions.json), фактический `tools/list`. Вход из CLI — [DirectPilot.cs](src/Flight/Pilot/DirectPilot.cs), из Flight — [MissionStage.cs](src/Flight/Pilot/MissionStage.cs). |
| Асинхронное исполнение | [CombatRun](src/Flight/Pilot/CombatRun.cs) ведёт `start/exchange/stop`. [CombatMission](src/Reflexes/Combat/CombatMission.cs) связывает зрение и исполнение. В [Combat](src/Reflexes/Combat/) `CombatVision` и `PveManeuver` распознают цель, `CombatReflex` рассчитывает манёвр, `CombatExecutor` исполняет. `OverviewSensor` и `TargetSelector` уже работают в наблюдении. |
| Ввод и сбои | [InputAuthority](src/Input/InputAuthority.cs) контролирует право ввода. Жесты строго по одному, отзыв оператора приоритетен. [Diagnostics](src/MCP/Diagnostics.cs) пишет отказы в `%LOCALAPPDATA%\EveOS\Logs\error.log`. Просмотр — `.\cmd_runners\observe\Diagnostics.cmd errors`. |

## Сборка и проверка без игры

Рабочая служба и контроль ввода — C# под .NET Framework x64. Исходники и флаги компиляции заданы в `.cmd`. При добавлении файла проверь [состав сборок](arcs/architecture-2/Inventory.ps1) DirectPilot и Flight. Python допустим для автономного разбора записей и сборки демонстрации.

В PowerShell из корня выбери нужные проверки. После правки C# пересобери затронутый EXE. Лаунчер может использовать старую сборку. **Без `check` запускается пилот.**

```powershell
.\cmd_runners\build\build-pilot.cmd
.\cmd_runners\pilot\Start-Astra-Mouse.cmd --debug check
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\arcs\architecture-2\Test-DirectPilot.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\arcs\architecture-2\a2-08\Test-AsyncCombat.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-PilotKnowledge.ps1
```

## Работа с оператором

- [Git](CONTRIBUTING.md) — рабочая ветка от актуального `dev`, слияние через PR, продвижение в `prod` только после проверки. Перед коммитом сверь индекс и список файлов. Репозиторий публичный. Частные настройки, ID сессий, записи полётов и снимки оставляй локально.

- Вопрос об архитектуре сам по себе не поручение менять код. При обсуждении сначала согласуй решение.
- Для наблюдения и управления EVE, включая испытания, используй только локальный MCP EveOS. Не используй Computer Use для EVE даже для активации окна или при недоступности MCP.
- Геометрию окна задаёт оператор. При переходе из чата к порученному действию Astra Light может один раз вызвать `eveos_mouse.focus_game` для активации EVE и переноса курсора внутрь клиента. Проверь [возвращённый кадр](MCP.md#работа-с-окном-eve) перед вводом. При потере фокуса во время жеста остановись без автоповтора.

## Передача контекста

При смене сессии сверь [план управления миссией](pilot-control/01-PLAN.md) и, если доступны, локальные `STOPPOINT.md` и `SESSION.md`. Эти журналы исключены из публичной истории. При расхождении проверь лаунчер, код и последний результат. Остальные подсистемы — в [карте проекта](docs/README.md).

При смене этапа, результата или блокера **обнови блок «Где остановились» на месте**. Укажи дату, что проверено и где, ограничения и следующий проверяемый шаг. Подробности оставь в чек-листе арки, точку продолжения — в STOPPOINT, решения — в SESSION.
