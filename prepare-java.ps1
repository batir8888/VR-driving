# Подключается из сборки клиента и программы проверок. Весь вывод сборки остаётся вне Git.
# Unity может унаследовать путь к модулям другой версии PowerShell.
$env:PSModulePath = (Join-Path $PSHOME 'Modules') + [IO.Path]::PathSeparator + $env:PSModulePath

function Get-PracticeHash([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
    finally { $sha.Dispose(); $stream.Dispose() }
}

function Get-PracticeJdk {
    $bin = if ($env:JAVA_HOME -and (Test-Path -LiteralPath (Join-Path $env:JAVA_HOME 'bin\javac.exe'))) {
        Join-Path $env:JAVA_HOME 'bin'
    } else {
        Split-Path (Get-Command javac.exe -ErrorAction Stop).Source
    }
    foreach ($tool in 'java','javac','jar','jlink') {
        if (-not (Test-Path -LiteralPath (Join-Path $bin "$tool.exe"))) { throw "Нет $tool.exe в $bin. Установите полный JDK 17 или новее." }
    }
    return $bin
}

function Get-PracticeDriver {
    $name = 'sqlite-jdbc-3.53.4.0.jar'
    $hash = 'BCB1F51E36F940867E83342F9EFBF5968AC44A6BEF4D397BB4AF7B17B45CD2FB'
    $deps = Join-Path $PSScriptRoot 'out\deps'
    [void][IO.Directory]::CreateDirectory($deps)
    $driver = Join-Path $deps $name
    if (-not (Test-Path -LiteralPath $driver)) {
        $url = "https://repo.maven.apache.org/maven2/org/xerial/sqlite-jdbc/3.53.4.0/$name"
        $download = "$driver.$PID.download"
        $ProgressPreference = 'SilentlyContinue'
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $download -TimeoutSec 120 -ErrorAction Stop
        if ((Get-PracticeHash $download) -ne $hash) { throw "Неверная контрольная сумма загрузки $url" }
        Move-Item -LiteralPath $download -Destination $driver
    }
    if ((Get-PracticeHash $driver) -ne $hash) { throw "Проверьте контрольную сумму $driver" }
    return $driver
}

function Test-PracticeEditor([string]$Project) {
    $file = Join-Path $Project 'Temp\UnityLockfile'
    if (!(Test-Path -LiteralPath $file)) {return $false}
    try {
        $handle = [IO.File]::Open($file,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::None)
        $handle.Dispose()
        return $false
    } catch [IO.IOException] {return $true}
}
