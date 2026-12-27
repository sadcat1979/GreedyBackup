<#
.SYNOPSIS
    Запускает или останавливает службу GreedyBackupService.

.DESCRIPTION
    Используется клиентом GreedyBackup для кнопок «Запустить» и «Остановить».
    Требует прав администратора. Данные в %ProgramData%\GreedyBackup не затрагиваются.

.EXAMPLE
    .\service-control.ps1 -Action Start
    .\service-control.ps1 -Action Stop
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Start', 'Stop')]
    [string]$Action,

    [string]$ServiceName = 'GreedyBackupService',

    [int]$TimeoutSeconds = 60,

    [string]$ResultFile = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'service-common.ps1')

function Wait-ServiceStatus {
    param([string]$Name, [string]$Status, [int]$Timeout)
    for ($i = 0; $i -lt ($Timeout * 2); $i++) {
        $svc = Get-Service -Name $Name -ErrorAction SilentlyContinue
        if (-not $svc) { return $false }
        if ($svc.Status.ToString() -eq $Status) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

try {
    if (-not (Test-Administrator)) {
        throw 'Требуются права администратора.'
    }

    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $svc) {
        throw "Служба $ServiceName не установлена."
    }

    if ($Action -eq 'Start') {
        if ($svc.Status -eq 'Running') {
            Write-Host "Служба $ServiceName уже запущена."
            Write-OperationResult -ResultFile $ResultFile -Success $true -Message "Служба $ServiceName уже запущена."
            exit 0
        }

        Write-Host "Запуск службы $ServiceName..."
        $startResult = Invoke-NativeCommand -FilePath 'sc.exe' -Arguments @('start', $ServiceName)
        if ($startResult.ExitCode -ne 0) {
            $current = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
            if (-not ($current -and $current.Status -eq 'Running')) {
                $currentStatus = if ($current) { $current.Status } else { 'не найдена' }
                throw ("Не удалось запустить службу {0} (код {1}, состояние: {2}). {3}" -f $ServiceName, $startResult.ExitCode, $currentStatus, $startResult.Output)
            }
        }
        if (-not (Wait-ServiceStatus -Name $ServiceName -Status 'Running' -Timeout $TimeoutSeconds)) {
            $status = (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue).Status
            throw ("Служба {0} не перешла в состояние «Работает» (текущее: {1}). {2}" -f $ServiceName, $status, $startResult.Output)
        }

        Write-Host "Служба $ServiceName запущена."
        Write-OperationResult -ResultFile $ResultFile -Success $true -Message "Служба $ServiceName запущена."
        exit 0
    }

    if ($svc.Status -eq 'Stopped') {
        Write-Host "Служба $ServiceName уже остановлена."
        Write-OperationResult -ResultFile $ResultFile -Success $true -Message "Служба $ServiceName уже остановлена."
        exit 0
    }

    Write-Host "Остановка службы $ServiceName..."
    $stopResult = Invoke-NativeCommand -FilePath 'sc.exe' -Arguments @('stop', $ServiceName)
    if ($stopResult.ExitCode -ne 0) {
        $current = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
        if (-not ($current -and $current.Status -eq 'Stopped')) {
            $currentStatus = if ($current) { $current.Status } else { 'не найдена' }
            throw ("Не удалось остановить службу {0} (код {1}, состояние: {2}). {3}" -f $ServiceName, $stopResult.ExitCode, $currentStatus, $stopResult.Output)
        }
    }
    if (-not (Wait-ServiceStatus -Name $ServiceName -Status 'Stopped' -Timeout $TimeoutSeconds)) {
        $status = (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue).Status
        throw ("Служба {0} не перешла в состояние «Остановлена» (текущее: {1}). {2}" -f $ServiceName, $status, $stopResult.Output)
    }

    Write-Host "Служба $ServiceName остановлена."
    Write-OperationResult -ResultFile $ResultFile -Success $true -Message "Служба $ServiceName остановлена."
    exit 0
}
catch {
    $errorMessage = $_.Exception.Message
    Write-OperationResult -ResultFile $ResultFile -Success $false -Message $errorMessage
    Write-Host ("ОШИБКА: {0}" -f $errorMessage) -ForegroundColor Red
    exit 1
}
