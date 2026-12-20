# 2026-11-05 (аудит №4, волна 0-A): ЕДИНСТВЕННЫЙ разрешённый способ запускать тесты NurMarketKassa.Tests.
#   powershell -ExecutionPolicy Bypass -File tools/qa/test-safe.ps1 [-Filter "FullyQualifiedName~Money"] [-TimeoutMinutes 15]
# 2026-11-06 (В14): фаза 2 — NurMarketKassa.UiTests (сквозные сценарии и снимки окон в Avalonia.Headless); тот же замок, та же временная папка данных,
#   тот же хэш-контроль настоящих данных. Выбор: -Phase all|unit|ui; отчёты расхождений снимков: %LOCALAPPDATA%\Temp\nurmarket-tests\ui-actual;
#   обновить эталоны сознательно: -UpdateSnapshots.
# 2026-11-11: в фазу ui входит «стабильность раскладки» (LayoutStabilityTests, проба UiTests/Harness/LayoutStabilityProbe.cs — пульсация ширины при прокрутке,
#   ресайзе, вкладках, масштабе, модалке, сворачивании; касса и разделы владельца); отдельно: -Phase ui -Filter "FullyQualifiedName~LayoutStabilityTests".
# Что делает:
#   1) NURMARKET_DATA_ROOT -> уникальная временная папка (все пути данных кассы — AppPaths.Roaming/Local — ведут внутрь неё; тесты
#      дополнительно создают свою подпапку run-XXXX и удаляют её при выходе); DESKTOP_MARKET_API_URL -> заглушка 127.0.0.1:9
#      (случайный сетевой вызов не дойдёт до боевого app.nurcrm.kg);
#   2) берёт общий замок сборки Global\NurMarketBuildLock (ПК 7,8 ГБ: ничего параллельно);
#   3) `dotnet test NurMarketKassa.Tests -m:1 -nodeReuse:false`;
#   4) сверяет SHA-256 настоящих %APPDATA%\NurMarketKassa\data\pos_local.db (+ -wal) и user-settings.json ДО и ПОСЛЕ и список изменённых
#      файлов; результат пишет в консоль и в %LOCALAPPDATA%\Temp\nurmarket-tests\test-safe-last-<id запуска>.txt (полный вывод — test-safe-output-<id>.txt; id уникален на запуск, 2026-11-06).
# Если касса запущена и сама пишет в pos_local.db, хэш может измениться без вины тестов — тогда смотрите список «изменённые файлы»:
# файлы с именами тестов (test-*, run-*) или новые файлы в боевой папке = тесты писали в боевые данные.
param(
    [string]$Filter = "",
    [int]$TimeoutMinutes = 15,
    # 2026-11-06 (В14): без -Project идут две фазы подряд — обычные тесты и сквозные тесты окон (Avalonia.Headless); с -Project — только указанный проект.
    [string]$Project = "",
    # 2026-11-06 (В14): all (по умолчанию) | unit (только NurMarketKassa.Tests) | ui (только NurMarketKassa.UiTests); при заданном -Project не учитывается.
    [ValidateSet("all", "unit", "ui")][string]$Phase = "all",
    # 2026-11-06 (В14): перезаписать эталоны снимков окон (NURMARKET_UI_UPDATE=1) — только после сознательного изменения вида.
    [switch]$UpdateSnapshots,
    # 2026-12-20: ПК 16 ГБ — после одной сборки несколько прогонов идут параллельно: --no-build и без замка сборки (собирать нечего, общих файлов сборки не трогают). Сначала обязательно собрать.
    [switch]$NoBuild
)
$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$solution = Join-Path $repo "NurMarketKassa.Avalonia"
$tempBase = Join-Path ([IO.Path]::GetTempPath()) "nurmarket-tests"
New-Item -ItemType Directory -Force -Path $tempBase | Out-Null
# 2026-11-06: файлы результата и полного вывода — с уникальным суффиксом запуска (раньше общие test-safe-last.txt / test-safe-output.txt, параллельные прогоны затирали друг друга).
$runId = [Guid]::NewGuid().ToString("N").Substring(0, 8)
$resultFile = Join-Path $tempBase "test-safe-last-$runId.txt"
$dataRoot = Join-Path $tempBase ("root-" + $runId)
New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null

# --- настоящие данные кассы: что охраняем
$realRoaming = [Environment]::GetFolderPath("ApplicationData")
$guarded = @(
    (Join-Path $realRoaming "NurMarketKassa\data\pos_local.db"),
    (Join-Path $realRoaming "NurMarketKassa\user-settings.json")
)

function Get-FileHashSafe([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return "<нет файла>" }
    try {
        $fs = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
        try { $sha = [Security.Cryptography.SHA256]::Create(); return ([BitConverter]::ToString($sha.ComputeHash($fs)) -replace "-", "") }
        finally { $fs.Dispose() }
    } catch { return "<не прочитан: $($_.Exception.Message)>" }
}

function Get-Snapshot {
    $snap = [ordered]@{}
    foreach ($f in $guarded) { $snap[$f] = Get-FileHashSafe $f }
    return $snap
}

# База в режиме WAL: записи сначала попадают в pos_local.db-wal, а сам .db меняется только при контрольной точке — хэш одного .db слаб.
# Поэтому дополнительно читаем (только чтение) число строк в Products и OfflineSales через python, если он есть.
function Get-DbCounts {
    $db = Join-Path $realRoaming "NurMarketKassa\data\pos_local.db"
    if (-not (Test-Path -LiteralPath $db)) { return "<нет базы>" }
    $py = Get-Command python -ErrorAction SilentlyContinue
    if (-not $py) { return "<python не найден>" }
    $code = "import sqlite3,sys; c=sqlite3.connect('file:'+sys.argv[1].replace(chr(92),'/')+'?mode=ro', uri=True, timeout=5); print(' '.join(t+'='+str(c.execute('select count(*) from '+t).fetchone()[0]) for t in ('Products','OfflineSales')))"
    try { return (& $py.Source -I -c $code $db 2>&1 | Out-String).Trim() } catch { return "<не прочитано: $($_.Exception.Message)>" }
}

# список файлов боевой папки с временем изменения — чтобы увидеть, ЧТО именно менялось
function Get-TreeStamp {
    $map = @{}
    $root = Join-Path $realRoaming "NurMarketKassa"
    if (Test-Path -LiteralPath $root) {
        Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch "\\(Logs|_previous)\\" -and $_.Name -notmatch "\.(db-wal|db-shm)$" } |
            ForEach-Object { $map[$_.FullName] = "$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }
    }
    return $map
}

$before = Get-Snapshot
$countsBefore = Get-DbCounts
$treeBefore = Get-TreeStamp

$mutex = New-Object System.Threading.Mutex($false, "Global\NurMarketBuildLock")
$got = $false
if ($NoBuild) { $got = $true; $mutex = $null } else {
try { $got = $mutex.WaitOne([TimeSpan]::FromMinutes($TimeoutMinutes)) } catch [System.Threading.AbandonedMutexException] { $got = $true }
}
if (-not $got) {
    $msg = "BUILD-LOCK-BUSY: другой агент собирает, повторите позже"
    $msg | Tee-Object -FilePath $resultFile
    exit 3
}
$testExit = 1
$outFile = Join-Path $tempBase "test-safe-output-$runId.txt"
try {
    $env:NURMARKET_DATA_ROOT = $dataRoot
    $env:DESKTOP_MARKET_API_URL = "http://127.0.0.1:9"
    Set-Location $solution
    if ($UpdateSnapshots) { $env:NURMARKET_UI_UPDATE = "1" }
    $projects = @()
    if ($Project) { $projects = @($Project) }
    else {
        if ($Phase -in @("all", "unit")) { $projects += "NurMarketKassa.Tests/NurMarketKassa.Tests.csproj" }
        if ($Phase -in @("all", "ui")) { $projects += "NurMarketKassa.UiTests/NurMarketKassa.UiTests.csproj" }
    }
    $testExit = 0
    "" | Out-File -FilePath $outFile -Encoding utf8
    foreach ($proj in $projects) {
        $dotnetArgs = @("test", $proj, "-m:1", "-nodeReuse:false", "--nologo")
        if ($NoBuild) { $dotnetArgs += "--no-build" }
        if ($Filter) { $dotnetArgs += @("--filter", $Filter) }
        # 2026-11-13: один зависший тест (незакрытое модальное окно в Headless) держал замок сборки часами (ReceivingPackBarUiTests, 10 часов) — тест, не ответивший 10 минут, прерывается (без дампа памяти), прогон завершается с отчётом
        $dotnetArgs += @("--blame-hang-timeout", "10m", "--blame-hang-dump-type", "none")
        $ErrorActionPreference = "Continue"
        "=== $proj ===" | Out-File -FilePath $outFile -Encoding utf8 -Append
        & dotnet @dotnetArgs 2>&1 | Out-File -FilePath $outFile -Encoding utf8 -Append
        if ($LASTEXITCODE -ne 0 -and $testExit -eq 0) { $testExit = $LASTEXITCODE }
        $ErrorActionPreference = "Stop"
    }
} finally {
    Remove-Item Env:\NURMARKET_DATA_ROOT -ErrorAction SilentlyContinue
    Remove-Item Env:\NURMARKET_UI_UPDATE -ErrorAction SilentlyContinue
    Remove-Item Env:\DESKTOP_MARKET_API_URL -ErrorAction SilentlyContinue
    if ($mutex) { $mutex.ReleaseMutex() }
}

$after = Get-Snapshot
$countsAfter = Get-DbCounts
$treeAfter = Get-TreeStamp

$changed = @()
foreach ($f in $guarded) { if ($before[$f] -ne $after[$f]) { $changed += $f } }
$touched = @()
foreach ($k in $treeAfter.Keys) { if (-not $treeBefore.ContainsKey($k)) { $touched += "новый: $k" } elseif ($treeBefore[$k] -ne $treeAfter[$k]) { $touched += "изменён: $k" } }
foreach ($k in $treeBefore.Keys) { if (-not $treeAfter.ContainsKey($k)) { $touched += "удалён: $k" } }

$summary = Select-String -Path $outFile -Pattern "Passed!|Failed!|Failed |error |Пройден|Не пройден|Total tests|Passed:|Failed:" | Select-Object -First 40 | ForEach-Object { $_.Line.Trim() }

$lines = @()
$lines += "test-safe: dotnet test EXIT=$testExit (проекты: $($projects -join ', '))"
$lines += "NURMARKET_DATA_ROOT (временная): $dataRoot"
$lines += $summary
$lines += "--- настоящие данные кассы ---"
$lines += "строк в базе (Products / OfflineSales) до: $countsBefore ; после: $countsAfter"
foreach ($f in $guarded) { $lines += ("{0}: {1}" -f (Split-Path $f -Leaf), $(if ($before[$f] -eq $after[$f]) { "НЕ ИЗМЕНЁН ($($after[$f].Substring(0, [Math]::Min(12, $after[$f].Length))))" } else { "ИЗМЕНЁН: $($before[$f]) -> $($after[$f])" })) }
if ($touched.Count -gt 0) { $lines += "изменённые файлы в боевой папке NurMarketKassa (без Logs):"; $lines += ($touched | ForEach-Object { "  " + $_ }) } else { $lines += "боевая папка NurMarketKassa: ни один файл не менялся" }
# Касса или программа владельца могут быть запущены и сами писать настройки/состояние (масштаб, шифрование ключей, «последний онлайн»).
# Тогда изменение user-settings.json/state.json — предупреждение (смотрите время и список выше), а не провал. Провал — только если
# изменилось число строк в базе (Products/OfflineSales) или кассы нет в запущенных, а файлы поменялись.
$running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like "NurMarket*" }).Count -gt 0
$failed = @()
if ($countsBefore -ne $countsAfter) { $failed += "число строк в базе: $countsBefore -> $countsAfter" }
if (-not $running -and $changed.Count -gt 0) { $failed += $changed }
$warn = @()
if ($running -and $changed.Count -gt 0) { $warn = $changed | ForEach-Object { Split-Path $_ -Leaf } }
$lines += "касса/программа владельца запущены: $running"
if ($failed.Count -gt 0) { $verdict = "РЕЗУЛЬТАТ: ПРОВАЛ, тесты, возможно, писали в настоящие данные: " + ($failed -join "; ") }
elseif ($warn.Count -gt 0) { $verdict = "РЕЗУЛЬТАТ: число строк в базе не изменилось; предупреждение: запущенная касса сама меняла " + ($warn -join ", ") }
else { $verdict = "РЕЗУЛЬТАТ: настоящие данные кассы не тронуты" }
$lines += $verdict
$lines += "Полный вывод dotnet test: $outFile"
$lines | Tee-Object -FilePath $resultFile

try { Remove-Item -Recurse -Force -LiteralPath $dataRoot -ErrorAction SilentlyContinue } catch {}
if ($testExit -ne 0) { exit $testExit }
if ($failed.Count -gt 0) { exit 4 }
exit 0
