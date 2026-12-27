<#
.SYNOPSIS
    Регистрирует службу GreedyBackupService в Windows SCM.

.DESCRIPTION
    Создаёт локальную группу GreedyBackupUsers (клиентский доступ к именованному каналу),
    создаёт службу с типом запуска «Автоматически (отложенный запуск)», настраивает
    восстановление 1/5/15 минут, права на каталог данных %ProgramData%\GreedyBackup
    и запускает службу.

    Учётная запись службы:
      LocalSystem     — по умолчанию; имеет все необходимые привилегии (VSS, чтение любых файлов).
      BackupService   — виртуальная учётная запись NT SERVICE\GreedyBackupService с привилегиями
                        SeBackupPrivilege/SeRestorePrivilege; рекомендуется для минимизации прав.
      WindowsUser     — обычная (локальная или доменная) учётная запись Windows; логин и пароль
                        запрашиваются в отдельном окне после подтверждения UAC. Пароль передаётся
                        службе напрямую (New-Service -Credential) и не попадает в командную строку.

    Скрипт выполняется от имени администратора. При обновлении существующая служба
    останавливается и пересоздаётся; данные в %ProgramData%\GreedyBackup сохраняются.

.EXAMPLE
    .\install-service.ps1 -ServiceExe "C:\Program Files\GreedyBackup\Service\GreedyBackup.Service.exe" -Account LocalSystem -ClientUser "DOMAIN\User"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ServiceExe,

    [ValidateSet('LocalSystem', 'BackupService', 'WindowsUser')]
    [string]$Account = 'LocalSystem',

    [System.Management.Automation.PSCredential]$Credential = $null,

    [switch]$AddCurrentUser,

    [string]$ClientUser = '',

    [switch]$NoStart,

    [string]$ServiceName = 'GreedyBackupService',
    [string]$DisplayName = 'GreedyBackup Service',
    [string]$GroupName = 'GreedyBackupUsers',
    [string]$DataDir = (Join-Path $env:ProgramData 'GreedyBackup'),

    [string]$ResultFile = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'service-common.ps1')

function Invoke-Sc {
    param([string[]]$ScArgs)
    $result = Invoke-NativeCommand -FilePath 'sc.exe' -Arguments $ScArgs
    if ($result.ExitCode -ne 0) {
        throw ("sc.exe {0} завершился с кодом {1}: {2}" -f ($ScArgs -join ' '), $result.ExitCode, $result.Output)
    }
    return $result.Output
}

function Invoke-Icacls {
    param([string[]]$Arguments)
    $result = Invoke-NativeCommand -FilePath 'icacls.exe' -Arguments $Arguments
    if ($result.ExitCode -ne 0) {
        throw ("icacls.exe {0} завершился с кодом {1}: {2}" -f ($Arguments -join ' '), $result.ExitCode, $result.Output)
    }
}

function Wait-ServiceRemoved {
    param([string]$Name, [int]$TimeoutSeconds = 30)
    for ($i = 0; $i -lt ($TimeoutSeconds * 2); $i++) {
        if (-not (Get-Service -Name $Name -ErrorAction SilentlyContinue)) {
            return $true
        }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

function Get-ServiceSid {
    param([string]$Name)
    try {
        $result = Invoke-NativeCommand -FilePath 'sc.exe' -Arguments @('showsid', $Name)
        $match = [regex]::Match($result.Output, 'S-1-[0-9-]+')
        if ($match.Success) {
            return $match.Value
        }
    } catch {
        # ignore
    }
    return $null
}

function Show-RecentServiceLog {
    $log = Get-ChildItem -Path (Join-Path $DataDir 'Logs') -Filter 'service-*.log' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($log) {
        Write-Host "Последние строки журнала службы ($($log.FullName)):"
        Get-Content -Path $log.FullName -Tail 20 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "  $_" }
    }
}

try {
    if (-not (Test-Administrator)) {
        throw 'Требуются права администратора. Запустите скрипт из командной строки, запущенной от имени администратора.'
    }

    if (-not (Test-Path -LiteralPath $ServiceExe)) {
        throw "Не найден исполняемый файл службы: $ServiceExe"
    }
    $ServiceExe = (Resolve-Path -LiteralPath $ServiceExe).Path

    $windowsUser = $null
    $windowsUserSid = $null
    if ($Account -eq 'WindowsUser') {
        if ($null -eq $Credential) {
            $Credential = Get-Credential -Message "Введите имя и пароль локальной или доменной учётной записи Windows (например, .\User или DOMAIN\User), под которой будет работать служба $ServiceName."
        }
        if ($null -eq $Credential) {
            throw 'Учётная запись Windows не выбрана.'
        }
        $windowsUser = $Credential.UserName
        $windowsUserSid = Get-AccountSid -UserName $windowsUser
        if (-not $windowsUserSid) {
            throw "Не удалось определить SID учётной записи Windows: $windowsUser"
        }
        try {
            Grant-AccountPrivileges -AccountSid $windowsUserSid -Privileges @('SeServiceLogonRight', 'SeBackupPrivilege', 'SeRestorePrivilege')
        } catch {
            throw ("Не удалось выдать права учётной записи Windows {0} ({1}): {2}" -f $windowsUser, $windowsUserSid, $_.Exception.Message)
        }
        Write-Host "  Учётная запись Windows: $windowsUser ($windowsUserSid)"
        Write-Host '  Выданы права входа в качестве службы и привилегии резервного копирования/восстановления.'
    }

    Write-Host "Регистрация службы $ServiceName..."
    Write-Host "  Исполняемый файл: $ServiceExe"
    Write-Host "  Учётная запись:   $Account"

    # --- 1. Группа для клиентов (доступ к именованному каналу) ---
    $groupProbe = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $GroupName)
    if ($groupProbe.ExitCode -ne 0) {
        $createResult = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $GroupName, '/add', '/comment:GreedyBackup')
        if ($createResult.ExitCode -ne 0) {
            throw ("Не удалось создать локальную группу {0}: {1}" -f $GroupName, $createResult.Output)
        }
        Write-Host "  Создана локальная группа $GroupName."
    } else {
        Write-Host "  Локальная группа $GroupName уже существует."
    }

    $usersToAdd = @()
    if ($AddCurrentUser) {
        $usersToAdd += "$env:USERDOMAIN\$env:USERNAME"
    }
    if (-not [string]::IsNullOrWhiteSpace($ClientUser)) {
        $usersToAdd += $ClientUser
    }
    foreach ($userToAdd in ($usersToAdd | Select-Object -Unique)) {
        Add-UserToLocalGroup -Group $GroupName -UserName $userToAdd
    }

    # --- 2. Пересоздание службы ---
    $existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($existing) {
        Write-Host "  Служба уже существует — остановка и пересоздание..."
        if ($existing.Status -ne 'Stopped') {
            try {
                Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
                $existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
            } catch {
                Invoke-NativeCommand -FilePath 'sc.exe' -Arguments @('stop', $ServiceName) | Out-Null
                Start-Sleep -Seconds 2
            }
        }
        Invoke-NativeCommand -FilePath 'sc.exe' -Arguments @('delete', $ServiceName) | Out-Null
        if (-not (Wait-ServiceRemoved -Name $ServiceName)) {
            throw "Не удалось удалить существующую службу $ServiceName (возможно, открыт диспетчер служб)."
        }
    }

    $binPath = "`"$ServiceExe`""
    # A virtual account must be named after the SCM service: NT SERVICE\<ServiceName>.
    $serviceAccount = $null
    if ($Account -eq 'BackupService') {
        $serviceAccount = "NT SERVICE\$ServiceName"
    }
    if ($Account -eq 'WindowsUser') {
        try {
            New-Service -Name $ServiceName -BinaryPathName $binPath -DisplayName $DisplayName `
                -StartupType Automatic -Credential $Credential -ErrorAction Stop | Out-Null
        } catch {
            throw ("Не удалось создать службу {0} с учётной записью Windows {1}: {2}" -f $ServiceName, $windowsUser, $_.Exception.Message)
        }
        $null = Invoke-Sc -ScArgs @('config', $ServiceName, 'start=', 'delayed-auto')
    } else {
        $createArgs = @('create', $ServiceName, 'binPath=', $binPath, 'start=', 'delayed-auto', 'DisplayName=', $DisplayName)
        if ($serviceAccount) {
            $createArgs += @('obj=', $serviceAccount)
        }
        $null = Invoke-Sc -ScArgs $createArgs
    }

    $null = Invoke-Sc -ScArgs @('description', $ServiceName, 'GreedyBackup: резервное копирование файлов и папок. Клиент подключается через именованный канал \\.\pipe\GreedyBackup.')

    # Восстановление: перезапуск через 1, 5 и 15 минут; сброс счётчика ошибок через сутки.
    $null = Invoke-Sc -ScArgs @('failure', $ServiceName, 'reset=', '86400', 'actions=', 'restart/60000/restart/300000/restart/900000')

    $serviceSid = $null
    if ($serviceAccount) {
        $serviceSid = Get-ServiceSid -Name $ServiceName
        if (-not $serviceSid) {
            throw "Не удалось определить SID учётной записи службы $serviceAccount."
        }
        try {
            Grant-AccountPrivileges -AccountSid $serviceSid -Privileges @('SeBackupPrivilege', 'SeRestorePrivilege')
        } catch {
            throw ("Не удалось выдать привилегии SeBackupPrivilege/SeRestorePrivilege учётной записи {0} ({1}): {2}" -f $serviceAccount, $serviceSid, $_.Exception.Message)
        }
        Write-Host "  Учётной записи $serviceAccount ($serviceSid) выданы привилегии SeBackupPrivilege/SeRestorePrivilege."
        # sc.exe privs задаёт обязательные привилегии службы; сами права уже выданы через LSA.
        $null = Invoke-Sc -ScArgs @('privs', $ServiceName, 'SeBackupPrivilege/SeRestorePrivilege')
    } elseif ($Account -eq 'WindowsUser') {
        # Права учётной записи уже выданы до создания службы; помечаем их обязательными для процесса службы.
        $null = Invoke-Sc -ScArgs @('privs', $ServiceName, 'SeBackupPrivilege/SeRestorePrivilege')
    }

    # --- 3. Права на каталог данных ---
    if (-not (Test-Path -LiteralPath $DataDir)) {
        New-Item -ItemType Directory -Path $DataDir -Force | Out-Null
    }
    # SYSTEM и Administrators — полный доступ, Users — только чтение (журналы и БД не изменяются клиентом).
    Invoke-Icacls -Arguments @($DataDir, '/inheritance:r',
        '/grant:r', '*S-1-5-18:(OI)(CI)F',
        '*S-1-5-32-544:(OI)(CI)F',
        '*S-1-5-32-545:(OI)(CI)R')

    if ($serviceAccount) {
        if ($serviceSid) {
            Invoke-Icacls -Arguments @($DataDir, '/grant:r', "*$serviceSid`:(OI)(CI)F")
            Write-Host "  Права на каталог данных выданы учётной записи службы ($serviceSid)."
        } else {
            Invoke-Icacls -Arguments @($DataDir, '/grant:r', "$($serviceAccount):(OI)(CI)F")
            Write-Host "  Права на каталог данных выданы $serviceAccount."
        }
    } elseif ($Account -eq 'WindowsUser') {
        Invoke-Icacls -Arguments @($DataDir, '/grant:r', "*$windowsUserSid`:(OI)(CI)F")
        Write-Host "  Права на каталог данных выданы учётной записи Windows ($windowsUserSid)."
    }

    # --- 4. Запуск службы ---
    if (-not $NoStart) {
        Write-Host "  Запуск службы..."
        $null = Invoke-Sc -ScArgs @('start', $ServiceName)
        $running = $false
        for ($i = 0; $i -lt 40; $i++) {
            Start-Sleep -Milliseconds 500
            $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
            if ($svc -and $svc.Status -eq 'Running') {
                $running = $true
                break
            }
        }
        if (-not $running) {
            Show-RecentServiceLog
            throw "Служба $ServiceName не перешла в состояние «Работает». Проверьте журнал службы и журнал событий Windows."
        }

        # Именованный канал создаётся сразу после старта; подождём немного.
        $pipeReady = $false
        for ($i = 0; $i -lt 20; $i++) {
            if (Test-Path '\\.\pipe\GreedyBackup') {
                $pipeReady = $true
                break
            }
            Start-Sleep -Milliseconds 500
        }
        if ($pipeReady) {
            Write-Host '  Служба запущена, канал \\.\pipe\GreedyBackup доступен.'
        } else {
            Write-Host '  Служба запущена (канал ещё не появился — проверьте журнал службы).'
        }
    } else {
        Write-Host '  Служба создана, запуск пропущен (-NoStart).'
    }

    Write-Host 'Готово.'
    if ($NoStart) {
        Write-OperationResult -ResultFile $ResultFile -Success $true -Message "Служба $ServiceName создана (запуск пропущен)."
    } else {
        Write-OperationResult -ResultFile $ResultFile -Success $true -Message "Служба $ServiceName установлена и запущена."
    }
    exit 0
}
catch {
    $errorMessage = $_.Exception.Message
    Write-OperationResult -ResultFile $ResultFile -Success $false -Message $errorMessage
    Write-Host ("ОШИБКА: {0}" -f $errorMessage) -ForegroundColor Red
    exit 1
}
