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
      BackupService   — виртуальная учётная запись NT SERVICE\BackupService с привилегиями
                        SeBackupPrivilege/SeRestorePrivilege; рекомендуется для минимизации прав.

    Скрипт выполняется от имени администратора. При обновлении существующая служба
    останавливается и пересоздаётся; данные в %ProgramData%\GreedyBackup сохраняются.

.EXAMPLE
    .\install-service.ps1 -ServiceExe "C:\Program Files\GreedyBackup\Service\GreedyBackup.Service.exe" -Account LocalSystem -AddCurrentUser
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ServiceExe,

    [ValidateSet('LocalSystem', 'BackupService')]
    [string]$Account = 'LocalSystem',

    [switch]$AddCurrentUser,

    [switch]$NoStart,

    [string]$ServiceName = 'GreedyBackupService',
    [string]$DisplayName = 'GreedyBackup Service',
    [string]$GroupName = 'GreedyBackupUsers',
    [string]$DataDir = (Join-Path $env:ProgramData 'GreedyBackup')
)

$ErrorActionPreference = 'Stop'

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Invoke-Sc {
    param([string[]]$ScArgs)
    $output = & sc.exe @ScArgs 2>&1
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        throw ("sc.exe {0} завершился с кодом {1}: {2}" -f ($ScArgs -join ' '), $code, ($output -join ' '))
    }
    return ($output | Out-String)
}

function Invoke-Icacls {
    param([string[]]$Arguments)
    $output = & icacls.exe @Arguments 2>&1
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        throw ("icacls.exe {0} завершился с кодом {1}: {2}" -f ($Arguments -join ' '), $code, ($output -join ' '))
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
        $out = & sc.exe showsid $Name 2>&1 | Out-String
        $match = [regex]::Match($out, 'S-1-[0-9-]+')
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

    Write-Host "Регистрация службы $ServiceName..."
    Write-Host "  Исполняемый файл: $ServiceExe"
    Write-Host "  Учётная запись:   $Account"

    # --- 1. Группа для клиентов (доступ к именованному каналу) ---
    & net.exe localgroup $GroupName 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) {
        $createOutput = & net.exe localgroup $GroupName /add /comment:"GreedyBackup client users" 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw ("Не удалось создать локальную группу {0}: {1}" -f $GroupName, ($createOutput -join ' '))
        }
        Write-Host "  Создана локальная группа $GroupName."
    } else {
        Write-Host "  Локальная группа $GroupName уже существует."
    }

    if ($AddCurrentUser) {
        $currentUser = "$env:USERDOMAIN\$env:USERNAME"
        $addOutput = & net.exe localgroup $GroupName $currentUser /add 2>&1
        if ($LASTEXITCODE -ne 0) {
            $members = (& net.exe localgroup $GroupName 2>&1 | Out-String)
            if ($members -notmatch [regex]::Escape($env:USERNAME)) {
                throw ("Не удалось добавить {0} в группу {1}: {2}" -f $currentUser, $GroupName, ($addOutput -join ' '))
            }
            Write-Host "  Пользователь $currentUser уже в группе $GroupName."
        } else {
            Write-Host "  Пользователь $currentUser добавлен в группу $GroupName (потребуется повторный вход для вступления в силу)."
        }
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
                & sc.exe stop $ServiceName 2>&1 | Out-Null
                Start-Sleep -Seconds 2
            }
        }
        & sc.exe delete $ServiceName 2>&1 | Out-Null
        if (-not (Wait-ServiceRemoved -Name $ServiceName)) {
            throw "Не удалось удалить существующую службу $ServiceName (возможно, открыт диспетчер служб)."
        }
    }

    $binPath = "`"$ServiceExe`""
    $createArgs = @('create', $ServiceName, 'binPath=', $binPath, 'start=', 'delayed-auto', 'DisplayName=', $DisplayName)
    if ($Account -eq 'BackupService') {
        $createArgs += @('obj=', 'NT SERVICE\BackupService')
    }
    $null = Invoke-Sc -ScArgs $createArgs

    $null = Invoke-Sc -ScArgs @('description', $ServiceName, 'GreedyBackup: резервное копирование файлов и папок. Клиент подключается через именованный канал \\.\pipe\GreedyBackup.')

    # Восстановление: перезапуск через 1, 5 и 15 минут; сброс счётчика ошибок через сутки.
    $null = Invoke-Sc -ScArgs @('failure', $ServiceName, 'reset=', '86400', 'actions=', 'restart/60000/restart/300000/restart/900000')

    if ($Account -eq 'BackupService') {
        # Минимально необходимые привилегии для чтения/восстановления файлов в обход ACL.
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

    if ($Account -eq 'BackupService') {
        $sid = Get-ServiceSid -Name $ServiceName
        if ($sid) {
            Invoke-Icacls -Arguments @($DataDir, '/grant:r', "*$sid`:(OI)(CI)F")
            Write-Host "  Права на каталог данных выданы учётной записи службы ($sid)."
        } else {
            Invoke-Icacls -Arguments @($DataDir, '/grant:r', 'NT SERVICE\BackupService:(OI)(CI)F')
            Write-Host "  Права на каталог данных выданы NT SERVICE\BackupService."
        }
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
    exit 0
}
catch {
    Write-Host ("ОШИБКА: {0}" -f $_.Exception.Message) -ForegroundColor Red
    exit 1
}
