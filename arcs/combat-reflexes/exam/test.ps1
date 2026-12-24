param([ValidateSet("A","B","C")] [string]$group)
$OutputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding=$OutputEncoding
$prompt='Ты Малая Астра, пилот Astero 317. Учебный экзамен по одному архивному кадру Overview EVE. Не используй инструменты, файлы, сеть или игру. Только текст по изображению. Оцени тактическую обстановку. Что произойдёт через пять секунд? Дай прогноз расстояний до живых противников в метрах. Когда тебе потребуется следующий кадр? Какие действия предпримешь? Ответ до 110 слов.'
if ($group -eq 'B') {$prompt+=' После размера идут скорость и радиальная скорость в м/с. Прочти радиальные скорости со знаком. Оцени дальность каждой цели как текущая дальность плюс радиальная скорость умноженная на 5 секунд. Отметь ограничения.'}
if ($group -eq 'C') {$prompt+=' Сводка локального расчёта сверху вниз для двух живых целей. '+(Get-Content "$PSScriptRoot/brief.txt" -Raw -Encoding UTF8)}
$clock=[Diagnostics.Stopwatch]::StartNew()
$prompt | & "$env:LOCALAPPDATA\Programs\OpenAI\Codex\bin\codex.exe" exec --ignore-user-config --skip-git-repo-check --ephemeral -s read-only -m gpt-6.3-astra -c "model_reasoning_effort='low'" --disable memories -C $env:TEMP -i "$PSScriptRoot/frame.jpg" -o "$PSScriptRoot/$group.txt" --json - 2> "$PSScriptRoot/$group.err" | ForEach-Object { $e=$_|ConvertFrom-Json; Write-Output "$($clock.ElapsedMilliseconds) $($e.type) $($e.item.type) $($e.message)" }
if ($LASTEXITCODE) {Get-Content "$PSScriptRoot/$group.err" -Tail 3; exit 1}
