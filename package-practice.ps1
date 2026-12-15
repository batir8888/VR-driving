param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'prepare-java.ps1')
$jdk = Get-PracticeJdk
$driver = Get-PracticeDriver
[void][IO.Directory]::CreateDirectory($Destination)
$runtime = Join-Path $Destination 'runtime'
if (!(Test-Path -LiteralPath (Join-Path $runtime 'bin\java.exe'))) {
    & (Join-Path $jdk 'jlink.exe') --add-modules 'java.sql,jdk.httpserver,jdk.unsupported,jdk.charsets' --strip-debug --no-header-files --no-man-pages --output $runtime
    if ($LASTEXITCODE) { throw 'jlink failed' }
}
$modules = & (Join-Path $runtime 'bin\java.exe') --list-modules
if (-not ($modules -match '^java.sql@')) { throw 'В выбранном каталоге находится старая сборка без java.sql. Выберите новый каталог для сборки.' }
$schema = Get-Item -LiteralPath (Join-Path $PSScriptRoot 'server-java\sql\schema.sql')
$sources = @(Get-ChildItem (Join-Path $PSScriptRoot 'server-java\src\sim\*.java') | Sort-Object Name)
$archive = Join-Path $Destination 'practice.jar'
$stamp = Join-Path (Split-Path $Destination) 'PracticeSources.sha256'
$hashes = @(($sources + $schema) | ForEach-Object {Get-PracticeHash $_.FullName}) -join ','
if (!(Test-Path -LiteralPath $archive) -or !(Test-Path -LiteralPath $stamp) -or (Get-Content -LiteralPath $stamp -Raw).Trim() -ne $hashes) {
    $classes = Join-Path $PSScriptRoot ("out\package\" + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($classes)
    & (Join-Path $jdk 'javac.exe') --release 17 -encoding UTF-8 -d $classes $sources.FullName
    if ($LASTEXITCODE) { throw 'javac failed' }
    Copy-Item -LiteralPath $schema.FullName -Destination $classes
    & (Join-Path $jdk 'jar.exe') cf $archive -C $classes sim -C $classes schema.sql
    if ($LASTEXITCODE) { throw 'jar failed' }
    $hashes | Set-Content -LiteralPath $stamp -Encoding Ascii
}
Copy-Item -LiteralPath $driver -Destination (Join-Path $Destination 'sqlite-jdbc.jar') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'data') -Destination $Destination -Recurse -Force
