<#
.SYNOPSIS
    Разрешает указанному пользователю доступ к службе GreedyBackupService.

.DESCRIPTION
    Создаёт локальную группу GreedyBackupUsers (если её ещё нет) и добавляет в неё
    пользователя. Служба GreedyBackupService выдаёт участникам группы доступ по их SID
    и автоматически обновляет ACL именованного канала, поэтому повторный вход в Windows
    не требуется. Скрипт требует прав администратора.

.EXAMPLE
    .\grant-service-access.ps1 -UserName "DOMAIN\User"
#>
[CmdletBinding()]
param(
    [string]$GroupName = 'GreedyBackupUsers',

    [string]$UserName = "$env:USERDOMAIN\$env:USERNAME",

    [string]$ResultFile = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'service-common.ps1')

try {
    if (-not (Test-Administrator)) {
        throw 'Требуются права администратора.'
    }
    if ([string]::IsNullOrWhiteSpace($UserName)) {
        throw 'Не указано имя пользователя.'
    }

    $groupProbe = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $GroupName)
    if ($groupProbe.ExitCode -ne 0) {
        $createResult = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $GroupName, '/add', '/comment:GreedyBackup')
        if ($createResult.ExitCode -ne 0) {
            throw ("Не удалось создать локальную группу {0}: {1}" -f $GroupName, $createResult.Output)
        }
        Write-Host "Создана локальная группа $GroupName."
    }

    $membersResult = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $GroupName)
    $leaf = ($UserName -split '\\')[-1]
    $alreadyMember = $membersResult.Output -match [regex]::Escape($leaf)

    $addResult = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $GroupName, $UserName, '/add')
    if ($addResult.ExitCode -ne 0) {
        $membersAfterResult = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $GroupName)
        if ($membersAfterResult.Output -notmatch [regex]::Escape($leaf)) {
            throw ("Не удалось добавить {0} в группу {1}: {2}" -f $UserName, $GroupName, $addResult.Output)
        }
        $alreadyMember = $true
    }

    if ($alreadyMember) {
        Write-Host "Пользователь $UserName уже состоит в группе $GroupName."
        Write-OperationResult -ResultFile $ResultFile -Success $true -Message "Пользователь $UserName уже состоит в группе $GroupName."
    } else {
        Write-Host "Пользователь $UserName добавлен в группу $GroupName (служба применит доступ автоматически)."
        Write-OperationResult -ResultFile $ResultFile -Success $true -Message "Пользователь $UserName добавлен в группу $GroupName."
    }
    exit 0
}
catch {
    $errorMessage = $_.Exception.Message
    Write-OperationResult -ResultFile $ResultFile -Success $false -Message $errorMessage
    Write-Host ("ОШИБКА: {0}" -f $errorMessage) -ForegroundColor Red
    exit 1
}
