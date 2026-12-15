param([string]$UnityCli='unity')
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$OutputEncoding = [Console]::OutputEncoding
$exe = (Get-Command $UnityCli -ErrorAction Stop).Source
$project = Join-Path $PSScriptRoot 'unity-client'
. (Join-Path $PSScriptRoot 'prepare-java.ps1')
if (Test-PracticeEditor $project) { throw 'Проект уже открыт. Сохраните изменения и закройте его перед проверкой.' }
$before = $env:PRACTICE_STORE
$folder = Join-Path $PSScriptRoot ('out\scene-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$null = New-Item -ItemType Directory -Path $folder
$env:PRACTICE_STORE = $folder
$flags = @('--caller','plugin','--skill','unity-pipeline','--project-path',$project,'--format','json')
function Invoke-UnityStep([string[]]$Arguments) {
    $out = @(& $exe @Arguments)
    if ($LASTEXITCODE) { throw "Unity CLI. $($out -join ' ')" }
    return ($out -join [Environment]::NewLine)
}
function Invoke-EditorStep([string[]]$Command) {
    Invoke-UnityStep (@('command') + $Command + $flags)
}
function Wait-PracticeEditor {
    $null = Invoke-UnityStep @('status','--project-path',$project,'--until-ready','--timeout','300','--format','json')
}
$opened = $false
try {
    Write-Host "Изолированное хранилище $folder"
    $started = (Invoke-UnityStep @('open',$project,'--batchmode','--until-ready','--timeout','600','--format','json')) | ConvertFrom-Json
    $opened = $true
    $editorId = $started.data.launchedPid
    $initial = (Invoke-EditorStep @('console','status')) | ConvertFrom-Json
    Invoke-EditorStep @('script','eval','--file',"$PSScriptRoot\tools\OpenScene.cs")
    Invoke-EditorStep @('editor.playmode','start')
    Wait-PracticeEditor
    Invoke-EditorStep @('script','eval','--file',"$PSScriptRoot\tools\WaitForScene.cs",'--timeout','70')
    Invoke-EditorStep @('script','eval','--file',"$PSScriptRoot\tools\SceneChecks.cs",'--timeout','360')
    $after = (Invoke-EditorStep @('console','get','--since',"$($initial.cursor)",'--level','error')) | ConvertFrom-Json
    if ($after.returned -ne 0 -or $after.groundTruth.compilationFailed -or $after.groundTruth.consoleErrors) {
        throw ($after.entries | ConvertTo-Json -Depth 4)
    }
    $lines = @(Get-Content -LiteralPath "$folder\scene-checks.txt" -Encoding UTF8)
    if ($lines.Count -ne 42 -or $lines -match '^\[FAIL\]') {throw 'Не все проверки пройдены.'}
    $lines | Where-Object {$_ -match 'a-00|Стоп-линия \||Сравнение двух выбранных'} | Write-Output
    Write-Host "Пройдено $($lines.Count) проверок в Unity. Ошибок в консоли нет."
    Invoke-EditorStep @('editor.playmode','stop')
    Wait-PracticeEditor
} finally {
    $env:PRACTICE_STORE = $before
    if ($opened) {
        $null = Invoke-UnityStep @('close',$project,'--format','json')
        if ($editorId) {
            $editor = Get-Process -Id $editorId -ErrorAction SilentlyContinue
            if ($editor) { [void]$editor.WaitForExit(60000) }
        }
    }
}
