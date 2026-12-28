<#
.SYNOPSIS
    Собирает установщик GreedyBackup: публикует службу и клиент, компилирует Inno Setup.

.DESCRIPTION
    Требования: .NET 8 SDK, Inno Setup 6 (ISCC.exe), 7za.exe в third_party\7zip
    (скачивается отдельно, см. third_party\7zip\README.md).

    Шаги:
      1. dotnet publish службы и клиента (Release, win-x64, self-contained) в installer\staging.
      2. Копирование 7za.exe и License.txt в staging\service.
      3. Компиляция installer\GreedyBackup.iss.
      4. Сборка переносимого архива dist\GreedyBackup-<Version>-win-x64.zip.
      5. Результаты: dist\GreedyBackup-Setup-<Version>.exe и dist\GreedyBackup-<Version>-win-x64.zip.

.EXAMPLE
    .\build.ps1
    .\build.ps1 -Version 1.0.1 -SkipPublish
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Version = '1.1.8',
    [string]$Iscc = '',
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'

$installerDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $installerDir
$stagingDir = Join-Path $installerDir 'staging'
$serviceStaging = Join-Path $stagingDir 'service'
$clientStaging = Join-Path $stagingDir 'client'
$distDir = Join-Path $repoRoot 'dist'
$issFile = Join-Path $installerDir 'GreedyBackup.iss'
$sevenZip = Join-Path $repoRoot 'third_party\7zip\7za.exe'

function Find-Iscc {
    param([string]$Explicit)
    if ($Explicit -and (Test-Path -LiteralPath $Explicit)) { return (Resolve-Path -LiteralPath $Explicit).Path }
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) { return $c }
    }
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw 'Не найден ISCC.exe (Inno Setup 6). Установите Inno Setup 6 или укажите -Iscc "путь\ISCC.exe".'
}

function Invoke-Dotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw ("dotnet {0} завершился с кодом {1}" -f ($Arguments -join ' '), $LASTEXITCODE)
    }
}

if (-not $SkipPublish) {
    Write-Host "== Публикация (версия $Version) =="
    if (Test-Path -LiteralPath $stagingDir) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $serviceStaging -Force | Out-Null
    New-Item -ItemType Directory -Path $clientStaging -Force | Out-Null

    Invoke-Dotnet @(
        'publish', (Join-Path $repoRoot 'src\GreedyBackup.Service\GreedyBackup.Service.csproj'),
        '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true',
        ('-p:Version={0}' -f $Version), '-o', $serviceStaging, '-v', 'q', '--nologo'
    )
    Invoke-Dotnet @(
        'publish', (Join-Path $repoRoot 'src\GreedyBackup.Client\GreedyBackup.Client.csproj'),
        '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true',
        ('-p:Version={0}' -f $Version), '-o', $clientStaging, '-v', 'q', '--nologo'
    )

    if (-not (Test-Path -LiteralPath $sevenZip)) {
        throw 'Не найден third_party\7zip\7za.exe. Скачайте 7-Zip Extra (см. third_party\7zip\README.md).'
    }
    Copy-Item -LiteralPath $sevenZip -Destination (Join-Path $serviceStaging '7za.exe') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'third_party\7zip\License.txt') -Destination (Join-Path $serviceStaging 'License.txt') -Force
}

$isccPath = Find-Iscc -Explicit $Iscc
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

Write-Host "== Компиляция установщика ($isccPath) =="
& $isccPath "/DMyAppVersion=$Version" $issFile
if ($LASTEXITCODE -ne 0) {
    throw ("ISCC завершился с кодом {0}" -f $LASTEXITCODE)
}

$setup = Join-Path $distDir ("GreedyBackup-Setup-{0}.exe" -f $Version)
if (-not (Test-Path -LiteralPath $setup)) {
    throw "Установщик не найден после компиляции: $setup"
}
$size = (Get-Item -LiteralPath $setup).Length
Write-Host ("Готово: {0} ({1:N1} МБ)" -f $setup, ($size / 1MB))

if (-not (Test-Path -LiteralPath $sevenZip)) {
    throw 'Не найден third_party\7zip\7za.exe для сборки переносимого архива.'
}

$serviceStaged = Join-Path $stagingDir 'service'
$clientStaged = Join-Path $stagingDir 'client'
if (-not (Test-Path -LiteralPath $serviceStaged) -or -not (Test-Path -LiteralPath $clientStaged)) {
    throw 'Нет staging\service или staging\client. Запустите сборку без -SkipPublish.'
}

Write-Host '== Сборка переносимого архива =='
$portableDir = Join-Path $stagingDir 'portable'
if (Test-Path -LiteralPath $portableDir) {
    Remove-Item -LiteralPath $portableDir -Recurse -Force
}
New-Item -ItemType Directory -Path (Join-Path $portableDir 'scripts') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $portableDir 'docs') -Force | Out-Null

Copy-Item -LiteralPath $serviceStaged -Destination (Join-Path $portableDir 'service') -Recurse -Force
Copy-Item -LiteralPath $clientStaged -Destination (Join-Path $portableDir 'client') -Recurse -Force
Copy-Item -Path (Join-Path $installerDir 'scripts\*.ps1') -Destination (Join-Path $portableDir 'scripts') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'README.md') -Destination $portableDir -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'docs\THIRD_PARTY_LICENSES.md') -Destination (Join-Path $portableDir 'docs') -Force
$releaseNotes = Join-Path $repoRoot ("docs\release-notes-{0}.md" -f $Version)
if (Test-Path -LiteralPath $releaseNotes) {
    Copy-Item -LiteralPath $releaseNotes -Destination (Join-Path $portableDir 'docs') -Force
}

$zipPath = Join-Path $distDir ("GreedyBackup-{0}-win-x64.zip" -f $Version)
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}
Push-Location $portableDir
try {
    & $sevenZip a -tzip -mx=5 -mmt=on $zipPath '*' | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw ("7za завершился с кодом {0} при сборке {1}" -f $LASTEXITCODE, $zipPath)
    }
}
finally {
    Pop-Location
}
Remove-Item -LiteralPath $portableDir -Recurse -Force

$zipSize = (Get-Item -LiteralPath $zipPath).Length
Write-Host ("Готово: {0} ({1:N1} МБ)" -f $zipPath, ($zipSize / 1MB))
