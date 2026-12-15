param([switch]$SkipUnity, [string]$UnityEditor)
# Запуск всегда получает новый каталог. Сервер не открывает историю занятий Unity.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$OutputEncoding = [Console]::OutputEncoding
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Set-Location -LiteralPath $PSScriptRoot
. (Join-Path $PSScriptRoot 'prepare-java.ps1')
$jdk = Get-PracticeJdk
$driver = Get-PracticeDriver
$run = 'out\test-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
$logs = Join-Path $run 'logs'
$classes = Join-Path $run 'server'
$store = Join-Path $run 'store'
$trajectories = Join-Path $run 'trajectories'
$null = New-Item -ItemType Directory -Path $logs,$classes,$trajectories
$java = Join-Path $jdk 'java.exe'
$cp = "$classes;$driver"
$opts = @('--enable-native-access=ALL-UNNAMED','-Dfile.encoding=UTF-8','-Dstdout.encoding=UTF-8','-Dstderr.encoding=UTF-8','-cp',$cp)

function Invoke-PracticeCheck([string]$Name,[scriptblock]$Command) {
    Write-Host "`n=== $Name ==="
    $ErrorActionPreference = 'Continue'
    $output = @(& $Command 2>&1 | ForEach-Object { "$_" })
    $exitCode = $LASTEXITCODE
    $path = Join-Path $logs "$Name.txt"
    $output | Out-File -FilePath $path -Encoding utf8
    $output | Select-Object -Last 2 | ForEach-Object { Write-Host $_ }
    if ($exitCode -ne 0 -or ($output -match '^\[FAIL\]')) { throw "Ошибка проверки $Name. Подробности в $path" }
}

function Start-PracticeServer {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $java
    $info.Arguments = "--enable-native-access=ALL-UNNAMED -Dfile.encoding=UTF-8 -cp ""$cp"" sim.PracticeHost data ""$store"""
    $info.WorkingDirectory = $PSScriptRoot
    $info.CreateNoWindow = $true
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $process = [Diagnostics.Process]::Start($info)
    try {
        $read = $process.StandardOutput.ReadLineAsync()
        if (-not $read.Wait(30000) -or $read.Result -notmatch '^\d+$') { throw 'Сервер не открыл порт' }
        $script:server = 'http://127.0.0.1:' + $read.Result
        return $process
    } catch { Stop-PracticeServer $process; throw }
}
function Stop-PracticeServer($Process) {
    $Process.StandardInput.Close()
    if (-not $Process.WaitForExit(5000)) { $Process.Kill(); $Process.WaitForExit() }
    $Process.Dispose()
}

Write-Host "Каталог проверки $run"
$sources = (Get-ChildItem 'server-java\src' -Recurse -Filter *.java).FullName
Invoke-PracticeCheck 'build-java' { & (Join-Path $jdk 'javac.exe') --release 17 -encoding UTF-8 -Xlint:all -Werror -d $classes $sources }
Copy-Item -LiteralPath 'server-java\sql\schema.sql' -Destination $classes
Invoke-PracticeCheck 'server-checks' { & $java @opts "-Dpractice.checks=$run\checks" checks.ServerChecks }
Invoke-PracticeCheck 'database-checks' { & $java @opts checks.DatabaseChecks "$run\integration" }
$demo = 'client-csharp\Simulator.Client.Demo'
$checks = 'client-csharp\Simulator.Client.Checks'
Invoke-PracticeCheck 'build-csharp' { dotnet build $demo -nologo -v q }
Invoke-PracticeCheck 'build-csharp-checks' { dotnet build $checks -nologo -v q }
Invoke-PracticeCheck 'client-checks' { dotnet run --no-build --project $checks -- data }
Invoke-PracticeCheck 'generate' { dotnet run --no-build --project $demo -- generate data $trajectories }
if (@(Get-ChildItem $trajectories -Filter '*.json').Count -ne 15) { throw 'Ожидалось 15 траекторий' }

$hostProcess = Start-PracticeServer
try {
    Invoke-PracticeCheck 'replay-normal' { dotnet run --no-build --project $demo -- replay $trajectories $server }
    Invoke-PracticeCheck 'replay-flaky' { dotnet run --no-build --project $demo -- replay $trajectories $server flaky }
    Invoke-PracticeCheck 'compare' { dotnet run --no-build --project $demo -- compare $server a-0015 }
    $first = (Invoke-WebRequest -UseBasicParsing -Uri "$server/attempts/a-0001/result").Content
} finally { Stop-PracticeServer $hostProcess }

$hostProcess = Start-PracticeServer
try {
    Invoke-PracticeCheck 'history-after-restart' { dotnet run --no-build --project $demo -- history $server }
    $history = Invoke-RestMethod -Uri "$server/attempts"
    $again = (Invoke-WebRequest -UseBasicParsing -Uri "$server/attempts/a-0001/result").Content
    if ($history.Count -ne 30 -or $first -cne $again) { throw 'Не совпадает история после перезапуска' }
    '[OK] После перезапуска доступны 30 попыток. Первый результат совпадает полностью.' | Tee-Object -Variable restart
    $restart | Out-File (Join-Path $logs 'restart.txt') -Encoding utf8
} finally { Stop-PracticeServer $hostProcess }
Invoke-PracticeCheck 'sql-audit' { & $java @opts checks.DemoAudit "$store\practice.sqlite" }
if (!$SkipUnity) {
    $version = ((Get-Content 'unity-client\ProjectSettings\ProjectVersion.txt' -First 1) -split ':')[1].Trim()
    if (!$UnityEditor) { $UnityEditor = "C:\Program Files\Unity\Hub\Editor\$version\Editor\Unity.exe" }
    if (!(Test-Path -LiteralPath $UnityEditor)) { throw "Укажите путь -UnityEditor или используйте -SkipUnity для проверки без редактора." }
    $unityLog = Join-Path $PSScriptRoot "$logs\unity-compile.txt"
    $project = Join-Path $PSScriptRoot 'unity-client'
    if (Test-PracticeEditor $project) { throw 'Закройте проект в Unity или используйте -SkipUnity.' }
    & $UnityEditor -batchmode -nographics -quit -projectPath $project -logFile $unityLog | Out-Null
    if ($LASTEXITCODE -ne 0 -or !(Test-Path "$project\Library\ScriptAssemblies\Assembly-CSharp.dll") -or
        (Select-String -LiteralPath $unityLog -SimpleMatch 'error CS')) { throw "Ошибка компиляции Unity. См. $unityLog" }
    Write-Host '[OK] Unity скомпилировала клиент'
} else { Write-Host 'Компиляция в Unity пропущена по параметру -SkipUnity.' }
Write-Host "Проверки завершены. Журналы в $logs, база $store\practice.sqlite."
