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

## Где остановились · 26 декабря 2026 · Combat Reflex

**Приоритет оператора — [#1 · Asynchronous Combat Reflex](https://github.com/VasyaLutiy/EveOs/issues/1).** Завершение #30 на паузе. Малая подтвердила ручной полёт с MWD. В [#2](https://github.com/VasyaLutiy/EveOs/issues/2) на Demo контакт сохраняется после перестановки, подмена Type сбрасывает подтверждение. На третьей записи #54 с тактической сеткой DirectPilot и Flight прочитали 119 из 120 панелей и 100 из 108 дистанций выделенной строки. Активный ввод на Huge закрыт.

**[Combat Reflex на Huge #58](https://github.com/VasyaLutiy/EveOs/issues/58)**. На записях #54 DirectPilot и Flight с общим OCR v7 прочитали 187/187 панелей, 185 дистанций с Radial. Проверены старт без имени, пропуск OCR после клика и один отзыв дронов на Demo. Размеченная пара дала одну E и последующий Keep 30. Адресат, MWD и заряд заданы стендом. Для приёмки нужны независимые показания, адресат на полном кадре и делегирование реальной моделью [#10](https://github.com/VasyaLutiy/EveOs/issues/10).

**[Ручной полёт Малой без MWD](docs/MANUAL-FLIGHT.md)** принят в новом чате DirectPilot на Astero-317 в рамках [#35](https://github.com/VasyaLutiy/EveOs/issues/35). [#49](https://github.com/VasyaLutiy/EveOs/pull/49) и [#50](https://github.com/VasyaLutiy/EveOs/pull/50) вошли в `dev` на `7ffc3bf`. На Huge в `standard` пилот пропустила старт на ходу, выполнила 11 коррекций четырьмя стрелками и один Ctrl+Space. Частичный облёт за 240,36 с, конечная скорость 0,0 м/с. [#48](https://github.com/VasyaLutiy/EveOs/issues/48) — отдельно проверить реальную LLM на стенде после Resume, при запрете старта, неполной видимости, перехвате и возврате курса от рефлекса.

**[Epic #30 · Keyboard Control & Module Execution](https://github.com/VasyaLutiy/EveOs/issues/30)**. В [#36](https://github.com/VasyaLutiy/EveOs/issues/36) сверены 30 кадров и 26 событий ввода. В `get_window.manualFlight` проверь `stopKey` и `steeringKeys`. Для стрелок опусти `uiReady`, для Ctrl+Space укажи `uiReady=true` без `holdMs` и `burst`. [Проверки #32](src/Input/PressKeyContract.cs) — `--key-contract`. При `visualStatus=not_checked` сверяй HUD, сетку и дистанции по кадрам. Приёмка модулей и проверка после Resume остаются открытыми.

**[MWD #31](https://github.com/VasyaLutiy/EveOs/issues/31) · [полёт принят](https://github.com/VasyaLutiy/EveOs/pull/42)**. На Demo прошла 31 проверка (`--mwd-confirmation`). На Huge при 10 Гц [проверка серии кадров](src/Input/MwdConfirmation.cs) подтвердила включение через 1 922 мс и отдельное выключение через 3 162 мс после отпускания. Самописец подтвердил по одному жесту Alt+F1. Пилот видела `MWD_ON`, но не нашла `MWD_OFF` в истории. В [#21](https://github.com/VasyaLutiy/EveOs/issues/21) проверь формирование и доставку события после пропуска. [Результат команды](docs/TELEMETRY.md#подтверждение-mwd-на-huge--31) и историю монитора проверяй отдельно.

**Отдельный случай MWD в [#48](https://github.com/VasyaLutiy/EveOs/issues/48).** В попытке со стартом мышью один Alt+F1 при выключенном мониторе дал `unconfirmed`, позднее виден `active`. Проверь пропуски с монитором и без него. Причина различия пока не установлена.

**Запуск** — `EveOS.Starter.exe` в корне. Все 40 скриптов перенесены в [cmd_runners](cmd_runners/README.md). Проверены 11 сборок и 6 тестовых скриптов. Новые сценарии регистрируй в [Catalog.cs](tools/Starter/Catalog.cs), затем пересобери GUI через [Build.ps1](tools/Starter/Build.ps1). При смене путей проверь обёртки EveElite и [чистую сборку](arcs/architecture-2/Test-CleanBuild.ps1).

**[Epic #16 · Ship Telemetry — Huge HUD](https://github.com/VasyaLutiy/EveOs/issues/16)** одобрен. В [#17](https://github.com/VasyaLutiy/EveOs/issues/17) DirectPilot v4 распознаёт позиции MWD и клоки в [`hugeHud.modules`](docs/TELEMETRY.md#иконки-модулей-на-huge). На 600 архивных кадрах подтверждены 577 позиций MWD и 555 клоки без подмен. В предполётной проверке v4 после PR #27 монитор подтвердил `mwd=inactive`.

**[MWD #18](https://github.com/VasyaLutiy/EveOs/issues/18) и [клока #19](https://github.com/VasyaLutiy/EveOs/issues/19)** — в `ship_telemetry` нужны несколько свежих кадров. На Demo проверены штатное отключение, потеря маскировки и разрыв наблюдения. Повтор 240 кадров дал один `CLOAK_OFF` и три перехода MWD, контрольные 360 кадров без переходов. Для стенда запусти `.\cmd_runners\tests\test-telemetry.cmd` с `--huge-slots`, `--huge-mwd` или `--huge-cloak`.

**[P0 · Команды модулей #22](https://github.com/VasyaLutiy/EveOs/issues/22)** — [проверка слота и результата](docs/TELEMETRY.md#разовая-команда-модулю-на-huge) работает в `press_key` с монитором и без него. На Demo прошла 41 проверка команд (`--huge-commands`), включая перехват. DirectPilot v4, Mouse и Flight собраны, лаунчер прошёл `--debug check`. Активный Combat Reflex на Huge остаётся закрыт. Для клоки сначала сверь F2 в клиенте. По [#20](https://github.com/VasyaLutiy/EveOs/issues/20) щит читается по углу дуги в `hugeHud.defence` и сверен с подсказкой клиента и [журналом боя](docs/TELEMETRY.md#сверка-щита-с-журналом-боя). Открыты броня ниже 94%, корпус и конденсатор.

**[Средний ряд #33](https://github.com/VasyaLutiy/EveOs/issues/33)** — сверяй [назначения и наблюдения](pilot-control/PILOT-PROFILE.md#инвентаризация-среднего-ряда) в `keyboard.middleSlots` и `keyboardFit.middleSlots`. На стенде пройдены 45 проверок (`--middle-slots`). На Huge откалиброваны первые четыре позиции. У штатного комплекта в среднем ряду назначена только Alt+F1. Alt+F4 запрещена. При смене монитора и разрешения см. [#41](https://github.com/VasyaLutiy/EveOs/issues/41).

**[Слоты модулей #34](https://github.com/VasyaLutiy/EveOs/issues/34)**. В [#30](https://github.com/VasyaLutiy/EveOs/issues/30) ручной полёт #35 принят без MWD. До #36 отдельно проверь #34 и стенд #48 после Resume. На прежнем HUD сверяй [калибровку иконок](docs/TELEMETRY.md#проверка-слота-на-прежнем-hud) со слотом и смещением привязки. Без `classicSlots` и для запасной позиции MWD доступно только наблюдение соответствующего модуля. Проверка Demo — `.\cmd_runners\tests\test-telemetry.cmd --module-slots`. До полётной приёмки сверь `keyboardFit` с текущим HUD и привязками клиента.

**[Epic #1 · Asynchronous Combat Reflex](https://github.com/VasyaLutiy/EveOs/issues/1)** · [Этап A2-08](https://github.com/VasyaLutiy/EveOs/milestone/1) · [Инженерный чек-лист](arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md)

Основной путь — обычный DirectPilot v4. Малая сама решает, как реагировать на внезапную угрозу. Тактика остаётся за LLM, удержание дистанции она может поручить C#. Не привязывай включение рефлекса к фразе оператора, локации или заранее заданному манёвру. Навигация независима от боевого цикла.

- **Проверено 25 декабря.** Воспроизведение двух архивов исходными версиями дало 0 расхождений. При новом чтении v7 устойчивых решений 110 и 62. Статистику нового чтения отличай от повтора записанных чисел (108 и 59).
- **Ограничения.** Для пассивной записи используй [combat_shadow_async](COMBAT-SHADOW.md). В обычном поручении combat_reflex_async без target только сопровождает контакты. На Huge автоматическое управление движением закрыто до конца запуска. На прежнем HUD для манёвра нужен выбранный NPC из каталога. Фоновое задание пропускает снимки, показания и разовые разрешённые команды дронам. Flight ранее выдавал unsupported_cli, сверяй текущую версию отдельно.
- **25 декабря · [#2](https://github.com/VasyaLutiy/EveOs/issues/2) и [#6](https://github.com/VasyaLutiy/EveOs/issues/6) приняты в dev** через [#62](https://github.com/VasyaLutiy/EveOs/pull/62) и [#63](https://github.com/VasyaLutiy/EveOs/pull/63). На Demo v9 после выделения B адресат Orbit остался A. Keep на B подтверждён отдельно. В третьей записи #54 при трёх одинаковых NPC адресат остался неизвестным. Калибровка на одной подписи. Ввод на Huge закрыт. По [#58](https://github.com/VasyaLutiy/EveOs/issues/58#issuecomment-8093867250) сначала замер шага 0 и [#64](https://github.com/VasyaLutiy/EveOs/issues/64#issuecomment-8093859680), переход через exchange и отзыв. Полный #7 отложен. В tools/list проверенной сборки без target доступно сопровождение. В [#65](https://github.com/VasyaLutiy/EveOs/pull/65) на клиенте за 60 с было 197/197 layout и 0 вводов. Из EveElite воспроизведён calibration_missing. После привязки эталонов к EXE на Demo проверяй calibrationMissing=0 и npcFrames>0. 26 декабря на 336cb8e в игре NPC 35/35, layout=0, effects=0, возраст p95 354 мс, интервал p95 363 мс. Остановка по запросу через 12,807 с при атаке и потере показания щита. Полные 60 с пока не проверены. Повтор только в безопасной обстановке. Для живого замера запусти [шаг 0](arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md#шаг-0) через «Испытание PR» с проверкой SHA. Решение [о W/E без MWD](https://github.com/VasyaLutiy/EveOs/issues/64#issuecomment-8094002740) относится к #64. Этот замер без ввода.
- **26 декабря · [#64 · манёвр по contactRef](https://github.com/VasyaLutiy/EveOs/issues/64)**. На Demo с пикселями Huge оба хоста дают один клик и одну W или E без имени, заряда и MWD. Поздний кадр 661 мс не обрывает запуск и не вызывает повтор. Проверка — `Test-AsyncCombat.ps1 -Contact`. На живом клиенте ввод закрыт, поручение возвращает `input_closed`. [Порядок и статусы](arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md#манёвр-по-contactref). На живом клиенте HUD на чёрном фоне не узнавался (6 кадров с NPC из 174), после правки центра дуги 103 из 108, возраст кадров не выше 399 мс, вводов 0. Одно предложение E на 18 км, ещё 5 поручений прерваны мышью или `ambiguous`. Непрерывных 60 с нет. Замер без чата — `tools/Probe-Contact.ps1`. Дальше [#67](https://github.com/VasyaLutiy/EveOs/issues/67) (обрывы от мыши) и [#68](https://github.com/VasyaLutiy/EveOs/issues/68) (кадр без дистанции), затем стенд #9.
- **26 декабря · [Epic #70](https://github.com/VasyaLutiy/EveOs/issues/70)**. Решение оператора: манёвр в бою только по захваченной цели, жест — удержать Q/W/E и нажать ЛКМ по её карточке. Правило заменяет клики рефлекса по Overview. В [#72](https://github.com/VasyaLutiy/EveOs/issues/72) [TargetCards.cs](src/Reflexes/Combat/TargetCards.cs) читает место, дистанцию и активную карточку, без ввода. На 654 кадрах ручной игры прочитано 779 из 809 дистанций. Светлый фон, три цели и повреждённая цель не проверены. В [#74](https://github.com/VasyaLutiy/EveOs/issues/74) [CardManeuver.cs](src/Reflexes/Combat/CardManeuver.cs) отдаёт одну W или E по карточке. Проверено на Demo. В игре с разового разрешения оператора один жест сменил Orbit 30 на Keep at Range 30, подтверждение по одному кадру. Версия с двумя кадрами в игре не проверена, ввод на Huge закрыт. Правило преследования [ChaseRule.cs](src/Reflexes/Combat/ChaseRule.cs) (Keep по карточке ближайшей угрозы, затем MWD с новым решением после каждого цикла) проверено на числах и [повторе пяти записей](arcs/architecture-2/a2-08/PILOT-REFLEX-CHECKLIST.md#правило-преследования--повтор-записей). Правки сделаны по этим же записям, нужна новая независимая. К заданиям и вводу не подключено. С флагом `retarget` поручение E по карточке отдаёт Keep и при уже включённом Keep, и по неактивной карточке. `confirmed` требует подсказку клиента под удержанной E и переход активной карточки, иначе `sent_unconfirmed`, а `not_sent` означает, что клика не было. Проверено на Demo, в игре такой жест и видимость подсказки под E не проверены. Дальше удержание дистанции по карточке, стенд [#9](https://github.com/VasyaLutiy/EveOs/issues/9), затем отдельное решение оператора о вводе.
- **26 декабря · [#76 · быстрые строки Overview](https://github.com/VasyaLutiy/EveOs/issues/76)**. Reader v10 на записях без игры. [OverviewDigits.cs](src/Reflexes/Combat/OverviewDigits.cs) сверяет цифры по пикселям с сеткой шрифта клиента, закрытая или сомнительная ячейка остаётся `null`. Строки читаются при курсоре над таблицей, дистанция меньше 1 000 м, быстрые Velocity и Radial, новое поле `Transversal`. Своя скорость ниже 100 м/с читается, значения с цифрой 8 пока нет. `Measurement.Caption` отличает другой приказ, запрос цели и пустое место. Эталоны сняты для одной раскладки колонок и первых трёх строк, лежат локально в `samples/motion/Digits-panel.png`. На живом клиенте v10 не проверен.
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
