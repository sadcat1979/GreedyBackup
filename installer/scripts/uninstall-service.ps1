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
    [switch]$RemoveData,
    [string]$ResultFile = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'service-common.ps1')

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
                Invoke-NativeCommand -FilePath 'sc.exe' -Arguments @('stop', $ServiceName) | Out-Null
                Start-Sleep -Seconds 2
            }
        }

        Write-Host "Удаление службы $ServiceName..."
        Invoke-NativeCommand -FilePath 'sc.exe' -Arguments @('delete', $ServiceName) | Out-Null

        $removed = $false
        for ($i = 0; $i -lt 60; $i++) {
            if (-not (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)) {
                $removed = $true
                break
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $removed) {
            throw "Служба $ServiceName отмечена к удалению, но ещё не исчезла. Закройте диспетчер служб и перезагрузитесь, затем повторите операцию."
        }
    } else {
        Write-Host "Служба $ServiceName не установлена."
    }

    if ($RemoveGroup) {
        $groupProbe = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $GroupName)
        if ($groupProbe.ExitCode -eq 0) {
            $deleteGroup = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $GroupName, '/delete')
            if ($deleteGroup.ExitCode -eq 0) {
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

    if ($svc) {
        $resultMessage = "Служба $ServiceName удалена."
    } else {
        $resultMessage = "Служба $ServiceName не установлена."
    }
    Write-OperationResult -ResultFile $ResultFile -Success $true -Message $resultMessage
    exit 0
}
catch {
    $errorMessage = $_.Exception.Message
    Write-OperationResult -ResultFile $ResultFile -Success $false -Message $errorMessage
    Write-Host ("ОШИБКА: {0}" -f $errorMessage) -ForegroundColor Red
    exit 1
}
