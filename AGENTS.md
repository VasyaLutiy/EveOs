# EveOS · Памятка инженеру

## Управление задачами · [GitHub Project EveOS · Development](https://github.com/users/VasyaLutiy/projects/6/views/1)

**Начни с Kanban.** Доска задаёт очередь и статусы. В [GitHub Issues](https://github.com/VasyaLutiy/EveOs/issues) смотри цель Epic, зависимости и критерии приёмки конкретной задачи.

1. Сверь поручение оператора с активными Issue и PR. Для новой задачи заведи Issue с критериями приёмки. Если нужно выбрать следующую задачу, бери из `Ready` с учётом приоритета. Задачи с незакрытыми зависимостями остаются в `Backlog`.
2. Переведи начатую задачу в `In progress`. Создай отдельную ветку от актуального `dev`. Проверь индекс перед коммитом. Открой PR в `dev`, укажи номер Issue, результаты и ограничения. Переведи карточку в `In review`.
3. Закрывай Issue и отмечай `Done` после выполнения критериев приёмки. Различай сборку, стенд и полёт. Проверь, какие зависимые задачи готовы к переходу в `Ready`. Продвигай проверенный `dev` в `prod` отдельным PR по [правилам Git](CONTRIBUTING.md).

**Перед приёмкой каждого PR** заполни в его описании раздел «Задание пилоту для полётных испытаний» по [шаблону](.github/pull_request_template.md). В одном блоке для копирования в чат Малой укажи, что проверить, с чего начать, какие действия разрешены, когда остановиться и что сообщить. Подготовку сборки и критерии зачёта оставь вне блока. Если полёт не нужен, укажи причину в этом же разделе. Решение о слиянии принимает оператор.

Доска приватная, репозиторий публичный. Если доска недоступна, сверь Issue и PR, сообщи, какой статус не удалось проверить или обновить. В GitHub публикуй только обезличенные итоги. Частные настройки, ID сессий, журналы и снимки оставляй локально.

## Проект

Рабочая копия — `EveOS-Clean`. Соседняя `EveOS` хранит прежний проект и полные записи испытаний. EveOS — личная демонстрация управления интерфейсом через мультимодальную LLM. Приоритеты — надёжность, проверяемый результат и перехват оператором. ISK/час не учитываем. Платный прокси выключен.

## Где остановились · 25 декабря 2026 · Combat Reflex

**Приоритет оператора — [#1 · Asynchronous Combat Reflex](https://github.com/VasyaLutiy/EveOs/issues/1).** Завершение #30 на паузе. Малая подтвердила ручной полёт с MWD. Для [#2](https://github.com/VasyaLutiy/EveOs/issues/2) воспроизведи [проверки на Demo](arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md#проверка-готовности-на-demo). Контакт переживает перестановку строк, но подмена Type сохраняет `stable`. Следующий шаг — устранить ложное подтверждение и сверять контакт при разном интервале между наблюдениями. Сохраняй Huge и тактическую сетку. Активный ввод на Huge пока закрыт.

**[P0 · Ручное управление #35](https://github.com/VasyaLutiy/EveOs/issues/35)**. На совместной сборке [#49](https://github.com/VasyaLutiy/EveOs/pull/49) и [#50](https://github.com/VasyaLutiy/EveOs/pull/50) оператор принял полёт без MWD. На ходу Малая пропустила старт, выполнила 11 коррекций всеми четырьмя стрелками и один Ctrl+Space. За 240,36 с — частичный облёт, остановка до 0,0 м/с. Сверка 30 кадров и 26 событий — в [#36](https://github.com/VasyaLutiy/EveOs/issues/36). В первой попытке с места разгон после двойного клика подтверждён, затем один Alt+F1 дал `unconfirmed` при позднем `active`. В [#48](https://github.com/VasyaLutiy/EveOs/issues/48) сравни новый чат и Resume на стенде, проверь перехват и неполную видимость. Повтор без MWD не проверяет задержку подтверждения модуля.

**[Epic #30 · Keyboard Control & Module Execution](https://github.com/VasyaLutiy/EveOs/issues/30)** — пилот подтвердила поворот Left на ходу и остановку Ctrl+Space. Для стрелок опускай `uiReady`. Для остановки указывай `uiReady=true` без `holdMs` и `burst`. [Правила #32](src/Input/PressKeyContract.cs) проверены на Demo (`--key-contract`). Ввод и эффект различай по журналу и кадрам. Решение о слиянии принимает оператор после своей сборки и испытаний. Epic закрываем после [#36](https://github.com/VasyaLutiy/EveOs/issues/36).

**[MWD #31](https://github.com/VasyaLutiy/EveOs/issues/31) · [полёт принят](https://github.com/VasyaLutiy/EveOs/pull/42)**. На Demo прошла 31 проверка (`--mwd-confirmation`). На Huge при 10 Гц [проверка серии кадров](src/Input/MwdConfirmation.cs) подтвердила включение через 1 922 мс и отдельное выключение через 3 162 мс после отпускания. Самописец подтвердил по одному жесту Alt+F1. Пилот видела `MWD_ON`, но не нашла `MWD_OFF` в истории. В [#21](https://github.com/VasyaLutiy/EveOs/issues/21) проверь формирование и доставку события после пропуска. [Результат команды](docs/TELEMETRY.md#подтверждение-mwd-на-huge--31) и историю монитора проверяй отдельно.

**Запуск** — `EveOS.Starter.exe` в корне. Все 39 скриптов перенесены в [cmd_runners](cmd_runners/README.md). Проверены 11 сборок и 6 тестовых скриптов. Новые сценарии регистрируй в [Catalog.cs](tools/Starter/Catalog.cs), затем пересобери GUI через [Build.ps1](tools/Starter/Build.ps1). При смене путей проверь обёртки EveElite и [чистую сборку](arcs/architecture-2/Test-CleanBuild.ps1).

**[Epic #16 · Ship Telemetry — Huge HUD](https://github.com/VasyaLutiy/EveOs/issues/16)** одобрен. В [#17](https://github.com/VasyaLutiy/EveOs/issues/17) DirectPilot v4 распознаёт позиции MWD и клоки в [`hugeHud.modules`](docs/TELEMETRY.md#иконки-модулей-на-huge). На 600 архивных кадрах подтверждены 577 позиций MWD и 555 клоки без подмен. В предполётной проверке v4 после PR #27 монитор подтвердил `mwd=inactive`.

**[MWD #18](https://github.com/VasyaLutiy/EveOs/issues/18) и [клока #19](https://github.com/VasyaLutiy/EveOs/issues/19)** — в `ship_telemetry` нужны несколько свежих кадров. На Demo проверены штатное отключение, потеря маскировки и разрыв наблюдения. Повтор 240 кадров дал один `CLOAK_OFF` и три перехода MWD, контрольные 360 кадров без переходов. Для стенда запусти `.\cmd_runners\tests\test-telemetry.cmd` с `--huge-slots`, `--huge-mwd` или `--huge-cloak`.

**[P0 · Команды модулей #22](https://github.com/VasyaLutiy/EveOs/issues/22)** — [проверка слота и результата](docs/TELEMETRY.md#разовая-команда-модулю-на-huge) работает в `press_key` с монитором и без него. На Demo прошла 41 проверка команд (`--huge-commands`), включая перехват. DirectPilot v4, Mouse и Flight собраны, лаунчер прошёл `--debug check`. Активный Combat Reflex на Huge остаётся закрыт. Для клоки сначала сверь F2 в клиенте. Для [#20](https://github.com/VasyaLutiy/EveOs/issues/20) нужны независимые численные эталоны приборов.

**[Средний ряд #33](https://github.com/VasyaLutiy/EveOs/issues/33)** — сверяй [назначения и наблюдения](pilot-control/PILOT-PROFILE.md#инвентаризация-среднего-ряда) в `keyboard.middleSlots` и `keyboardFit.middleSlots`. На стенде пройдены 45 проверок (`--middle-slots`). На Huge откалиброваны первые четыре позиции. У штатного комплекта в среднем ряду назначена только Alt+F1. Alt+F4 запрещена. При смене монитора и разрешения см. [#41](https://github.com/VasyaLutiy/EveOs/issues/41).

**[Epic #1 · Asynchronous Combat Reflex](https://github.com/VasyaLutiy/EveOs/issues/1)** · [Этап A2-08](https://github.com/VasyaLutiy/EveOs/milestone/1) · [Инженерный чек-лист](arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md)

Основной путь — обычный DirectPilot v4. Малая сама решает, как реагировать на внезапную угрозу. Тактика остаётся за LLM, удержание дистанции она может поручить C#. Не привязывай включение рефлекса к фразе оператора, локации или заранее заданному манёвру. Навигация независима от боевого цикла.

- **Проверено.** Обновлены роль и 10 навыков. На Demo прошли 145 проверок DirectPilot и 17 проверок async. В 11E-1 записано 299 кадров без ввода. В 11E-2 Малая сама нажала Keep. Самостоятельное делегирование в полёте пока не подтверждено. Локальный отчёт — `arcs/architecture-2/a2-08/MOTION-11E.md`.
- **Ограничения.** На Huge доступно только наблюдение [combat_shadow_async](COMBAT-SHADOW.md). Активный `combat_reflex_async` стартует с одним выбранным NPC из каталога имён и `objective=band`. Во время работы `combat_busy` блокирует снимки и дронов. Отдельно Flight выдаёт `unsupported_cli` — ожидает 0.179.0, установлен 0.180.0.
- **Следующий шаг** — [#2 · сопровождение цели без обязательного Name](https://github.com/VasyaLutiy/EveOs/issues/2) (§4 чек-листа). Учитывай Ship Type, захват, агрессию, дистанцию и Radial. По кадрам 6 и 8 в 11E-2 различай контакт Overview, выделение и адресата манёвра. Допускай расхождение дистанций и пропуски OCR при включённой тактической сетке. При сомнении в цели пропусти ввод, продолжай наблюдение.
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

- Вопрос об архитектуре сам по себе не поручение менять код. При обсуждении сначала согласуй решение.
- Для наблюдения и управления EVE, включая испытания, используй только локальный MCP EveOS. Не используй Computer Use для EVE даже для активации окна или при недоступности MCP.
- Геометрию окна задаёт оператор. При переходе из чата к порученному действию Astra Light может один раз вызвать `eveos_mouse.focus_game` для активации EVE и переноса курсора внутрь клиента. Проверь [возвращённый кадр](MCP.md#работа-с-окном-eve) перед вводом. При потере фокуса во время жеста остановись без автоповтора.

## Передача контекста

После сверки доски и Issue уточни технический контекст по [плану управления миссией](pilot-control/01-PLAN.md) и, если доступны, локальным `STOPPOINT.md` и `SESSION.md`. При расхождении проверь лаунчер, код и последний результат. Остальные подсистемы — в [карте проекта](docs/README.md).

При смене этапа, результата или блокера **обнови блок «Где остановились» на месте**. Укажи дату, ссылку на Issue, что проверено и где, ограничения и следующий проверяемый шаг. Оставь технические подробности в чек-листе арки, точку продолжения — в STOPPOINT, решения — в SESSION. Очередь задач здесь не дублируй.
