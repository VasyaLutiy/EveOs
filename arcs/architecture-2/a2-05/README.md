# A2-05 · Карта рабочего кода

23 декабря 2026 · [план](../CHECKLIST.md) · [86 переносов](moves.csv) · [сборки](targets.csv) · [потребители каждого файла](consumers.csv) · [ресурсы](resources.csv) · [результаты](results.csv)

## Где искать код

| Каталог | Ответственность |
|---|---|
| [Core](../../../src/Core/) | JSON и общие операции с журналами |
| [Input](../../../src/Input/) | Окно, жесты, клавиши, InputHost и отзыв разрешения через InputAuthority |
| [MCP](../../../src/MCP/) | Сервер, каталог инструментов, сессия, диагностика |
| [Vision](../../../src/Vision/) | Профили захвата и ScanText. Методу Words передают изображение D-scan, дроны и Combat |
| [Reflexes](../../../src/Reflexes/) | Combat, DScan, Drones, Hacking и HUD. Специфические правила распознавания остаются с рефлексом |
| [Navigation](../../../src/Navigation/) и [Atlas](../../../src/Atlas/) | Маршруты, небесные тела, MCP навигации и хранилище экспедиции. Три пакета данных остались в [navigator](../../../navigator/). Mouse и прямой пилот подключают Store отдельно |
| [Simulation](../../../src/Simulation/) | Синтетическая панель подскана только для CAPTURE_ONLY с DSCAN |
| [tests/Flight](../../../tests/Flight/) | Проверки и имитация полёта. Флаг FLIGHT_CHECKS включает проверочные режимы Run-Pilot и Run-Senior |
| [tools](../../../tools/) | Автономные утилиты CaptureCheck и Diagnostics |

## Кто управляет

- [Pilot](../../../src/Flight/Pilot/) принимает поручение. RolePolicy ограничивает каталог, FlightPermit выдаёт канал на одно поручение. InputAuthority повторно проверяет право перед фактическим вводом. [Прямой пилот](../DIRECT-PILOT.md) и Flight используют одинаковый набор исходников управления и рефлексов.
- [Senior](../../../src/Flight/Senior/) ведёт диалог, управляет миссией и обрабатывает остановку. Функция Require перенесена из тестовых Checks в SeniorProgram. Рабочая служба проверяет отсутствие конкурирующего EveOS.DirectPilot.
- [Command](../../../src/Flight/Command/) доставляет поручение и ответ. В [клиент](../../../cmd_runners/build/build-command.cmd) входят только CommandClient, CommandPipe и Json. У него нет устройства ввода.
- [Event Bus](../../../src/EventBus/) публикует события и обслуживает наблюдение. Отзыв управления работает независимо от очереди событий. Имена тем, [конфигурация](../../../pilot-control/event-bus.json), [права](../../../pilot-control/permissions.json) и [промпты](../../../pilot-control/prompts/) сохранены.

Раньше Run-Pilot и build-pilot записывали разные программы в один файл. Теперь тренажёр использует `bin\EveOS.Pilot.exe`, прямой CLI — `bin\EveOS.DirectPilot.exe`. Команды оператора сохранены. Рабочие сборки Pilot и Senior не включают проверочные файлы. Отдельные режимы самопроверки выбираются теми же CMD.

## Что проверено

49 команд компилятора .NET Framework и семь штатных наборов завершились с кодом 0. Для каждого компонента использованы соответствующие проверки общей серии. Смежные переносы проверялись совместно. После последнего перемещения CaptureCheck и CommandClient повторно собраны build.cmd и build-command.cmd в отдельной копии. Проект SDK учтён только в карте.

| Проверка | Результат |
|---|---|
| Smoke, DScanAngle, ControlTests | Калибровка Hacking, угол подскана, перехват ввода и отпускание клавиш прошли |
| NavigatorTests, DroneTests, HudTests | Навигация и Atlas, дроны и HUD прошли |
| MovementBench, CombatExecutionTests, Test-DirectPilot | Решения, исполнение и 27 проверок полномочий прошли |
| Run-Pilot --test и Run-Senior --test | Валидация поручений и передача управления прошли |
| Run-Senior --prompts, --roles-test, --event-test, --flight-test | Проверены права, изоляция рабочего каталога, события, остановка, перехват и истечение 5 секунд |
| Test-Boundaries и Test-FlightBuild | 16 рабочих целей с учётом SDK. Flight собран без arcs из 65 исходников, загружены 22 эталона |
| Оба лаунчера EveElite с check | В новой и возобновлённой беседе выбран DirectPilot |

При длинном временном пути первая проверка ролей вернула ошибку файловой системы. В коротком изолированном TEMP она прошла. Причина ошибки не установлена. Полевой тест относится к A2-06.

### Повтор из корня EveOS

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\arcs\architecture-2\Test-Boundaries.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\arcs\architecture-2\Baseline.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\arcs\architecture-2\Test-DirectPilot.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\arcs\architecture-2\Test-FlightBuild.ps1
.\tests\build-dscan-demo.cmd
.\Run-Pilot.cmd --test
.\Run-Senior.cmd --test
.\Run-Senior.cmd --prompts
.\Run-Senior.cmd --roles-test
.\Run-Senior.cmd --event-test
.\Run-Senior.cmd --flight-test
```

## Откат

Локальная копия исходного состояния сохранена в `%LOCALAPPDATA%\EveOS\Backups\A2-05-468ec4cc`. Использовать [пары путей](moves.csv) и [изменённые файлы](updated.txt). Для отката компонента сравнить текущие файлы с копией, сохранить последующие правки оператора, восстановить прежние пути и соответствующие команды компиляции вместе. Новые файлы арки и Test-Boundaries отсутствовали в исходной ревизии. Повторить профильный тест. Возврат старых имён EXE восстанавливает конфликт тренажёра с CLI.
