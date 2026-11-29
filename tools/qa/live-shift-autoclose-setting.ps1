# 2026-11-28: живая проверка записи серверной настройки ShiftAutoClose (ServerShiftAutoClose в кассе) — ТОЛЬКО на тестовом аккаунте (NBS / «ТЕСТ Хозмаг»).
#   powershell -ExecutionPolicy Bypass -File tools/qa/live-shift-autoclose-setting.ps1 -ConfirmTestAccount [-ReadOnly] [-Base https://app.nurcrm.kg/]
# Логин и пароль — ТОЛЬКО из переменных окружения NURMARKET_LIVE_EMAIL и NURMARKET_LIVE_PASSWORD (в файлы, журнал и вывод не попадают; токен тоже не печатается).
# Что делает (общий документ настроек компании api/main/app-settings/nurmarket-mobile/ — им пользуется и мобилка, поэтому осторожно):
#   1) вход (без ключа устройства — слот не занимается), GET документа: список ключей, у каждого ключа хэш значения, текущее значение ShiftAutoClose (или «нет»);
#   2) (без -ReadOnly) PATCH ТОЛЬКО ключа ShiftAutoClose = {"enabled": false} (если у ключа были другие поля, например hours, они остаются);
#   3) GET-проверка: ShiftAutoClose.enabled = false, ВСЕ соседние ключи на месте, значения соседей не изменились;
#   4) ВОЗВРАТ прежнего значения: ключа не было — PATCH {"ShiftAutoClose": null} (null удаляет ключ); был — PATCH прежнего значения как было;
#   5) GET-проверка возврата: ключ как до проверки, соседи на месте. Итог «ПРОВЕРКА ПРОЙДЕНА / НЕТ»; код выхода 0 — всё хорошо, 1 — провал, 2 — не заданы условия.
# Чего скрипт НЕ делает: не трогает другие ключи, не открывает смену, не пробивает чек, не запускает кассу. Кассирский вход (роль без прав на общие настройки) получит 403 — это тоже
# нормальный результат («не владелец/админ»), записи нет. Если запись прошла, а возврат не удался, скрипт громко пишет «ВЕРНИТЕ ВРУЧНУЮ» и прежнее значение ключа.
param(
    [switch]$ConfirmTestAccount,
    [switch]$ReadOnly,
    [string]$Base = "https://app.nurcrm.kg/"
)
$ErrorActionPreference = "Stop"
if (-not $ConfirmTestAccount) {
    Write-Host "Нужен ключ -ConfirmTestAccount: прогон — только на ТЕСТОВОМ аккаунте (NBS / «ТЕСТ Хозмаг»), не на настоящем магазине клиента." -ForegroundColor Yellow
    exit 2
}
$email = $env:NURMARKET_LIVE_EMAIL
$password = $env:NURMARKET_LIVE_PASSWORD
if ([string]::IsNullOrWhiteSpace($email) -or [string]::IsNullOrWhiteSpace($password)) {
    Write-Host "Задайте NURMARKET_LIVE_EMAIL и NURMARKET_LIVE_PASSWORD (тестовый аккаунт) в этом окне PowerShell. В файлы они не пишутся." -ForegroundColor Yellow
    exit 2
}
$Base = $Base.TrimEnd("/") + "/"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$Path = "api/main/app-settings/nurmarket-mobile/"
$Key = "ShiftAutoClose"

function Invoke-Api([string]$method, [string]$path, $body, [hashtable]$headers) {
    try {
        $req = @{ Uri = ($Base + $path); Method = $method; UseBasicParsing = $true; TimeoutSec = 60; Headers = $headers }
        if ($null -ne $body) {
            $req.Body = [Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Compress -Depth 20))
            $req.ContentType = "application/json; charset=utf-8"
        }
        $resp = Invoke-WebRequest @req
        $json = $null
        try { $json = $resp.Content | ConvertFrom-Json } catch { }
        return [pscustomobject]@{ Ok = $true; Status = [int]$resp.StatusCode; Json = $json; Error = $null }
    } catch {
        $status = 0
        $text = $_.Exception.Message
        if ($_.Exception.Response) {
            $status = [int]$_.Exception.Response.StatusCode
            try { $text = (New-Object IO.StreamReader($_.Exception.Response.GetResponseStream())).ReadToEnd() } catch { }
        }
        if ($text.Length -gt 200) { $text = $text.Substring(0, 200) }
        return [pscustomobject]@{ Ok = $false; Status = $status; Json = $null; Error = $text }
    }
}

function Hash-Of($value) {
    $text = ConvertTo-Json -InputObject $value -Compress -Depth 20
    $sha = [Security.Cryptography.SHA256]::Create()
    return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes([string]$text))) -replace "-", "").Substring(0, 12)
}

# Снимок документа: имя ключа -> хэш значения (значения чужих ключей не печатаем и не сохраняем).
function Read-Snapshot([hashtable]$h) {
    $r = Invoke-Api "GET" $Path $null $h
    if (-not $r.Ok) { throw "GET $Path : HTTP $($r.Status) $($r.Error)" }
    if ($null -eq $r.Json -or -not ($r.Json.PSObject.Properties.Name -contains "settings")) { throw "ответ без поля settings" }
    $settings = $r.Json.settings
    $keys = [ordered]@{}
    $raw = $null
    if ($null -ne $settings) {
        foreach ($p in $settings.PSObject.Properties) {
            $keys[$p.Name] = Hash-Of $p.Value
            if ($p.Name -eq $Key) { $raw = $p.Value }
        }
    }
    return [pscustomobject]@{ Keys = $keys; Own = $raw; HasOwn = $keys.Contains($Key) }
}

function Own-Describe($snap) {
    if (-not $snap.HasOwn) { return "ключа нет" }
    return ConvertTo-Json -InputObject $snap.Own -Compress -Depth 20
}

function Is-Off($own) {
    if ($null -eq $own) { return $false }
    if ($own -is [string]) { try { $own = $own | ConvertFrom-Json } catch { return $false } }
    return ($own.PSObject.Properties.Name -contains "enabled") -and ($own.enabled -eq $false)
}

$failed = $false
Write-Host "=== Серверная настройка ShiftAutoClose, документ nurmarket-mobile, сервер $Base ===" -ForegroundColor Cyan
$login = Invoke-Api "POST" "api/users/auth/login/" @{ email = $email.Trim(); password = $password } @{}
if (-not $login.Ok -or -not $login.Json -or -not $login.Json.access) {
    $why = if ($login.Ok) { "в ответе нет токена" } else { "HTTP $($login.Status): $($login.Error)" }
    $why = $why -replace [regex]::Escape($password), "***"
    Write-Host "[ПРОВАЛ] Вход тестового аккаунта — $why" -ForegroundColor Red
    exit 1
}
$h = @{ Authorization = "Bearer " + $login.Json.access }
$login = $null; $password = $null

$before = Read-Snapshot $h
Write-Host ("[OK] Было: ключей в документе {0}, {1}: {2}" -f $before.Keys.Count, $Key, (Own-Describe $before))
if ($ReadOnly) { Write-Host "Режим -ReadOnly: ничего не записано." -ForegroundColor Green; exit 0 }
if (Is-Off $before.Own) { Write-Host "[OK] Уже выключено (enabled=false) — касса ничего бы не писала; для проверки записи сначала включите (enabled=true) вручную." -ForegroundColor Green; exit 0 }

# значение для записи: прежнее, но enabled=false (другие поля остаются)
$value = [ordered]@{}
$own = $before.Own
if ($own -is [string]) { try { $own = $own | ConvertFrom-Json } catch { $own = $null } }
if ($before.HasOwn -and $null -eq $own) { Write-Host "[ПРОВАЛ] ключ $Key на сервере в незнакомом виде — не трогаю." -ForegroundColor Red; exit 1 }
if ($before.HasOwn -and $own -is [System.Management.Automation.PSCustomObject]) {
    foreach ($p in $own.PSObject.Properties) { $value[$p.Name] = $p.Value }
}
$value["enabled"] = $false

$w = Invoke-Api "PATCH" $Path @{ $Key = $value } $h
if (-not $w.Ok) {
    if ($w.Status -eq 403) { Write-Host "[OK] 403: у этого входа нет прав на общие настройки (не владелец/админ) — записи нет, как и должно быть." -ForegroundColor Yellow; exit 0 }
    Write-Host "[ПРОВАЛ] PATCH: HTTP $($w.Status) $($w.Error)" -ForegroundColor Red
    exit 1
}
Write-Host "[OK] PATCH отправлен (только ключ $Key)."

$mid = Read-Snapshot $h
$lost = @($before.Keys.Keys | Where-Object { $_ -ne $Key -and -not $mid.Keys.Contains($_) })
$changed = @($before.Keys.Keys | Where-Object { $_ -ne $Key -and $mid.Keys.Contains($_) -and $mid.Keys[$_] -ne $before.Keys[$_] })
if (-not (Is-Off $mid.Own)) { Write-Host "[ПРОВАЛ] после записи $Key не выключен: $(Own-Describe $mid)" -ForegroundColor Red; $failed = $true }
else { Write-Host "[OK] После записи: $Key = $(Own-Describe $mid)" -ForegroundColor Green }
if ($lost.Count -gt 0) { Write-Host ("[ПРОВАЛ] Пропали соседние ключи: {0}" -f ($lost -join ", ")) -ForegroundColor Red; $failed = $true }
else { Write-Host ("[OK] Соседние ключи на месте ({0})." -f ($mid.Keys.Count - 1)) -ForegroundColor Green }
if ($changed.Count -gt 0) { Write-Host ("[ПРЕДУПРЕЖДЕНИЕ] Значения соседних ключей изменились: {0} (возможно, их менял другой экземпляр между чтениями)" -f ($changed -join ", ")) -ForegroundColor Yellow }

# возврат прежнего значения
$restoreBody = if ($before.HasOwn) { @{ $Key = $before.Own } } else { @{ $Key = $null } }
$rr = Invoke-Api "PATCH" $Path $restoreBody $h
if (-not $rr.Ok) {
    Write-Host ("[ПРОВАЛ] ВОЗВРАТ не удался (HTTP {0}). ВЕРНИТЕ ВРУЧНУЮ ключ {1}: {2}" -f $rr.Status, $Key, (Own-Describe $before)) -ForegroundColor Red
    exit 1
}
$end = Read-Snapshot $h
$sameOwn = ($before.HasOwn -eq $end.HasOwn) -and (-not $before.HasOwn -or ($before.Keys[$Key] -eq $end.Keys[$Key]))
$lostEnd = @($before.Keys.Keys | Where-Object { $_ -ne $Key -and -not $end.Keys.Contains($_) })
if ($sameOwn -and $lostEnd.Count -eq 0) { Write-Host "[OK] Возврат: $Key как до проверки ($(Own-Describe $end)), соседние ключи на месте." -ForegroundColor Green }
else {
    Write-Host ("[ПРОВАЛ] После возврата документ отличается от исходного (ключ {0} совпадает: {1}, пропавших соседей: {2}). ВЕРНИТЕ ВРУЧНУЮ: {3}" -f $Key, $sameOwn, $lostEnd.Count, (Own-Describe $before)) -ForegroundColor Red
    $failed = $true
}
if ($failed) { Write-Host "=== ПРОВЕРКА НЕ ПРОЙДЕНА ===" -ForegroundColor Red; exit 1 }
Write-Host "=== ПРОВЕРКА ПРОЙДЕНА ===" -ForegroundColor Green
exit 0
