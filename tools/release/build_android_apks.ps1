# 2026-12-12 (решение владельца, замер C:\Users\User\NurMarket-test\perf\a1212): сборка трёх APK выпуска Android.
#   1) универсальный nurmarket-kassa-android-X.apk — БЕЗ AOT (-p:RunAOTCompilation=false): три архитектуры с AOT весили 278 МБ,
#      а им пользуются только кассы 1.18.6 и старше (берут первый .apk выпуска) и редкие x86_64; новые кассы берут APK под свою архитектуру;
#   2) nurmarket-kassa-android-X-arm64-v8a.apk — с AOT (как в csproj);
#   3) nurmarket-kassa-android-X-armeabi-v7a.apk — с AOT (Sunmi T2 Mini). Ловушка: `-r android-arm` падает (NU1101 linux-bionic-arm),
#      поэтому на время этой сборки в Android.csproj прописываются RuntimeIdentifier и RuntimeIdentifiers = android-arm, потом файл
#      возвращается байт в байт (без RuntimeIdentifier APK выходит без нативных библиотек).
# versionCode у всех трёх один (AndroidCreatePackagePerAbi НЕ включать — см. AI_HANDOFF.md, «APK по архитектурам с 1.18.7»).
# Пароль ключа берётся из C:\Users\User\Documents\NurMarket-keys\README.txt в переменную среды и НЕ печатается.
# Публикация — отдельно: python tools/release/pub_android.py X ПАПКА_APK [--stable].
# Запуск из корня репозитория:
#   powershell -ExecutionPolicy Bypass -File tools/release/build_android_apks.ps1 -Version 1.18.8 [-OutDir C:\...\apk] [-Only universal,arm64,arm]
# Сборка занимает 30–45 мин (AOT одной архитектуры ~12 мин). ПК 7,8 ГБ: при OutOfMemory — `dotnet build-server shutdown` и повтор.
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$OutDir = "",
    [ValidateSet("universal", "arm64", "arm")][string[]]$Only = @("universal", "arm64", "arm")
)
# Не "Stop": в PowerShell 5.1 строки stderr у dotnet (2>&1) стали бы прерывающими ошибками. Ошибки — явным throw.
$ErrorActionPreference = "Continue"

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$sln = Join-Path $repo "NurMarketKassa.Avalonia"
$proj = Join-Path $sln "NurMarketKassa.Android\NurMarketKassa.Android.csproj"
$keys = "C:\Users\User\Documents\NurMarket-keys"
$keystore = Join-Path $keys "nurmarket-android.keystore"
$jbr = "C:\Program Files\Android\Android Studio\jbr"
if (-not $OutDir) { $OutDir = Join-Path $env:USERPROFILE ("NurMarket-rel" + ($Version -replace '\.', '') + "\apk") }
$work = Join-Path (Split-Path -Parent $OutDir) "android-build"
New-Item -ItemType Directory -Force -Path $OutDir, $work | Out-Null

# Пароль хранилища — строка после «Пароль хранилища» в README.txt рядом с ключом (как в сборках 1.18.7).
$readme = Get-Content (Join-Path $keys "README.txt") -Encoding UTF8
$idx = -1
for ($k = 0; $k -lt $readme.Count; $k++) { if ($readme[$k] -like "*Пароль хранилища*") { $idx = $k + 1; break } }
if ($idx -lt 0 -or $idx -ge $readme.Count -or -not $readme[$idx].Trim()) { Write-Output "NO-PASS: в README.txt не найден пароль хранилища"; exit 4 }
$env:NURKS_PASS = $readme[$idx].Trim()
$env:JAVA_HOME = $jbr

$ridLine = "<RuntimeIdentifiers>android-arm;android-arm64;android-x64</RuntimeIdentifiers>"
$armLine = "<RuntimeIdentifier>android-arm</RuntimeIdentifier><RuntimeIdentifiers>android-arm</RuntimeIdentifiers>"

# Вывод внутри функции — только Write-Host/Out-Host: всё, что попадёт в поток вывода, станет частью возвращаемого пути.
function Invoke-ApkBuild([string]$Name, [string]$Suffix, [string[]]$Extra, [switch]$ArmCsproj) {
    $out = Join-Path $work $Name
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    # Общий замок сборки (другие исполнители собирают и гоняют тесты в той же рабочей копии).
    $m = New-Object System.Threading.Mutex($false, "Global\NurMarketBuildLock")
    $got = $false
    try { $got = $m.WaitOne(3600000) } catch [System.Threading.AbandonedMutexException] { $got = $true }
    if (-not $got) { throw "BUILD-LOCK-BUSY: замок сборки занят больше часа" }
    $globalJson = Join-Path $repo "global.json"
    $madeGlobal = $false
    $backup = $null
    try {
        # Android-нагрузка стоит у SDK 8.0.4xx; на ПК есть и SDK 10 — на время сборки закрепляем 8.0.422.
        if (-not (Test-Path $globalJson)) {
            Set-Content -Path $globalJson -Value '{"sdk":{"version":"8.0.422","rollForward":"disable"}}' -Encoding ASCII
            $madeGlobal = $true
        }
        if ($ArmCsproj) {
            $backup = [System.IO.File]::ReadAllBytes($proj)
            $text = [System.IO.File]::ReadAllText($proj)
            if (-not $text.Contains($ridLine)) { throw "в Android.csproj нет строки $ridLine — поправьте скрипт" }
            $bom = $backup.Length -ge 3 -and $backup[0] -eq 0xEF -and $backup[1] -eq 0xBB -and $backup[2] -eq 0xBF
            [System.IO.File]::WriteAllText($proj, $text.Replace($ridLine, $armLine), (New-Object System.Text.UTF8Encoding($bom)))
        }
        Push-Location $sln
        try {
            $sw = [Diagnostics.Stopwatch]::StartNew()
            Write-Host "=== $Name ($Version): сборка…"
            & dotnet publish $proj -c Release -o $out @Extra `
                -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=$keystore -p:AndroidSigningKeyAlias=nurmarket `
                -p:AndroidSigningStorePass=env:NURKS_PASS -p:AndroidSigningKeyPass=env:NURKS_PASS `
                "-p:JavaSdkDirectory=$jbr" -nologo -v q -m:1 -nodeReuse:false 2>&1 |
                Select-String -Pattern "error [A-Z]+[0-9]+|error :|OutOfMemory" | Select-Object -First 30 | Out-Host
            $code = $LASTEXITCODE
            Write-Host ("=== {0}: EXIT={1}, {2:N0} с" -f $Name, $code, $sw.Elapsed.TotalSeconds)
            if ($code -ne 0) { throw "сборка $Name упала (EXIT=$code)" }
        } finally { Pop-Location }
    } finally {
        if ($null -ne $backup) { [System.IO.File]::WriteAllBytes($proj, $backup) }
        if ($madeGlobal) { Remove-Item $globalJson -ErrorAction SilentlyContinue }
        $m.ReleaseMutex()
    }
    $apk = Get-ChildItem $out -Filter "*-Signed.apk" | Select-Object -First 1
    if (-not $apk) { throw "в $out нет подписанного APK" }
    $dst = Join-Path $OutDir ("nurmarket-kassa-android-$Version$Suffix.apk")
    Copy-Item $apk.FullName $dst -Force
    return $dst
}

# Проверка содержимого: нужные архитектуры есть, у редких сборок (OpenXml, QuestPDF, MiniExcel, XML) нет AOT-кода, универсальный — без AOT.
function Test-Apk([string]$Path, [string[]]$Abis, [bool]$Aot) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $names = $zip.Entries | ForEach-Object { $_.FullName }
        foreach ($abi in $Abis) {
            if (-not ($names -like "lib/$abi/libmonosgen-2.0.so")) { throw "$Path`: нет lib/$abi/libmonosgen-2.0.so" }
        }
        $aotFiles = @($names -like "lib/*/libaot-*")
        if ($Aot -and $aotFiles.Count -eq 0) { throw "$Path`: нет AOT-кода (libaot-*), а должен быть" }
        if (-not $Aot -and $aotFiles.Count -gt 0) { throw "$Path`: есть AOT-код ($($aotFiles.Count) файлов), а универсальный должен быть без AOT" }
        $rare = @($aotFiles | Where-Object { $_ -match "libaot-(DocumentFormat\.OpenXml|System\.Private\.Xml\.dll|QuestPDF|MiniExcel)" })
        if ($rare.Count -gt 0) { throw "$Path`: у редких сборок есть AOT-код: $($rare -join ', ')" }
    } finally { $zip.Dispose() }
}

try {
    $built = @{}
    if ($Only -contains "universal") {
        $built.universal = Invoke-ApkBuild "universal" "" @("-p:RunAOTCompilation=false")
        Test-Apk $built.universal @("arm64-v8a", "armeabi-v7a", "x86_64") $false
    }
    if ($Only -contains "arm64") {
        $built.arm64 = Invoke-ApkBuild "arm64" "-arm64-v8a" @("-r", "android-arm64", "-p:RuntimeIdentifiers=android-arm64")
        Test-Apk $built.arm64 @("arm64-v8a") $true
    }
    if ($Only -contains "arm") {
        $built.arm = Invoke-ApkBuild "arm" "-armeabi-v7a" @() -ArmCsproj
        Test-Apk $built.arm @("armeabi-v7a") $true
    }
    foreach ($p in $built.Values) { Write-Output ("{0}  {1:N1} МБ" -f (Split-Path -Leaf $p), ((Get-Item $p).Length / 1MB)) }
    Write-Output "ГОТОВО: $OutDir (публикация: python tools/release/pub_android.py $Version $OutDir [--stable])"
} finally {
    Remove-Item Env:NURKS_PASS -ErrorAction SilentlyContinue
}
