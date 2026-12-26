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
      4. Результат: dist\GreedyBackup-Setup-<Version>.exe.

.EXAMPLE
    .\build.ps1
    .\build.ps1 -Version 1.0.1 -SkipPublish
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Version = '1.0.0',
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

    $sevenZip = Join-Path $repoRoot 'third_party\7zip\7za.exe'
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
