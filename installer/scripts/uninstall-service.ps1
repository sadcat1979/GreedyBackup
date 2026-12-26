<#
.SYNOPSIS
    Останавливает и удаляет службу GreedyBackupService.

.DESCRIPTION
    Вызывается установщиком при деинсталляции (до удаления файлов). Данные в
    %ProgramData%\GreedyBackup по умолчанию сохраняются: это задания, журналы и
    резервные копии пользователя. Для их удаления укажите -RemoveData.
    Группа GreedyBackupUsers удаляется только с ключом -RemoveGroup.

.EXAMPLE
    .\uninstall-service.ps1
    .\uninstall-service.ps1 -RemoveGroup -RemoveData
#>
[CmdletBinding()]
param(
    [string]$ServiceName = 'GreedyBackupService',
    [string]$GroupName = 'GreedyBackupUsers',
    [string]$DataDir = (Join-Path $env:ProgramData 'GreedyBackup'),
    [switch]$RemoveGroup,
    [switch]$RemoveData
)

$ErrorActionPreference = 'Stop'

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

try {
    if (-not (Test-Administrator)) {
        throw 'Требуются права администратора.'
    }

    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($svc) {
        if ($svc.Status -ne 'Stopped') {
            Write-Host "Остановка службы $ServiceName..."
            try {
                Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
                $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
            } catch {
                & sc.exe stop $ServiceName 2>&1 | Out-Null
                Start-Sleep -Seconds 2
            }
        }

        Write-Host "Удаление службы $ServiceName..."
        & sc.exe delete $ServiceName 2>&1 | Out-Null

        $removed = $false
        for ($i = 0; $i -lt 60; $i++) {
            if (-not (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)) {
                $removed = $true
                break
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $removed) {
            Write-Host "ВНИМАНИЕ: служба $ServiceName отмечена к удалению, но ещё не исчезла (закройте диспетчер служб и перезагрузитесь)."
        }
    } else {
        Write-Host "Служба $ServiceName не установлена."
    }

    if ($RemoveGroup) {
        $members = (& net.exe localgroup $GroupName 2>&1 | Out-String)
        if ($LASTEXITCODE -eq 0) {
            & net.exe localgroup $GroupName /delete 2>&1 | Out-Null
            if ($LASTEXITCODE -eq 0) {
                Write-Host "Локальная группа $GroupName удалена."
            } else {
                Write-Host "Группа $GroupName не удалена (возможно, в ней остались пользователи)."
            }
        }
    }

    if ($RemoveData) {
        $programData = [System.IO.Path]::GetFullPath($env:ProgramData).TrimEnd('\')
        $target = [System.IO.Path]::GetFullPath($DataDir).TrimEnd('\')
        if ($target.StartsWith($programData + '\GreedyBackup', [System.StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $target)) {
            Remove-Item -LiteralPath $target -Recurse -Force
            Write-Host "Каталог данных $target удалён."
        }
    }

    exit 0
}
catch {
    Write-Host ("ОШИБКА: {0}" -f $_.Exception.Message) -ForegroundColor Red
    exit 1
}
