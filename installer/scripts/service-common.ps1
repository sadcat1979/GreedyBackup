# Общие функции скриптов обслуживания GreedyBackup.
# Файл должен храниться в UTF-8 с BOM: его запускает Windows PowerShell 5.1.

function Write-OperationResult {
    param([string]$ResultFile, [bool]$Success, [string]$Message)
    if ([string]::IsNullOrWhiteSpace($ResultFile)) { return }
    try {
        $payload = @{ success = $Success; message = $Message } | ConvertTo-Json -Compress
        [System.IO.File]::WriteAllText($ResultFile, $payload, (New-Object System.Text.UTF8Encoding($false)))
    } catch {
        # The result file is best effort; the exit code remains authoritative.
    }
}

# Runs a native executable without letting its stderr become a terminating
# NativeCommandError when $ErrorActionPreference is 'Stop' (Windows PowerShell 5.1).
function Invoke-NativeCommand {
    param(
        [Parameter(Mandatory = $true)]
        [string]$FilePath,
        [string[]]$Arguments = @()
    )
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $FilePath @Arguments 2>&1)
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }
    $text = (($lines | ForEach-Object { $_.ToString() }) -join [Environment]::NewLine)
    return [pscustomobject]@{ ExitCode = $code; Output = $text }
}

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-AccountSid {
    param([Parameter(Mandatory = $true)][string]$UserName)
    $name = $UserName.Trim()
    if ($name.StartsWith('.\')) {
        $name = $name.Substring(2)
    }
    try {
        $account = New-Object System.Security.Principal.NTAccount($name)
        return $account.Translate([System.Security.Principal.SecurityIdentifier]).Value
    } catch {
        return $null
    }
}

function Add-UserToLocalGroup {
    param([string]$Group, [string]$UserName)
    if ([string]::IsNullOrWhiteSpace($UserName)) { return }

    Write-Host "  Добавление пользователя $UserName в группу $Group..."
    $addResult = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $Group, $UserName, '/add')
    if ($addResult.ExitCode -ne 0) {
        $membersResult = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', $Group)
        $leaf = ($UserName -split '\\')[-1]
        if ($membersResult.Output -notmatch [regex]::Escape($leaf)) {
            throw ("Не удалось добавить {0} в группу {1}: {2}" -f $UserName, $Group, $addResult.Output)
        }
        Write-Host "  Пользователь $UserName уже состоит в группе $Group."
    } else {
        Write-Host "  Пользователь $UserName добавлен в группу $Group (служба применит доступ автоматически)."
    }
}

# Grants account rights (for example SeBackupPrivilege/SeRestorePrivilege) in the local
# security policy. sc.exe privs only marks privileges as REQUIRED by the service; it does
# not grant them to the service account. Without this step a virtual account such as
# NT SERVICE\GreedyBackupService fails at start with error 1297.
function Grant-AccountPrivileges {
    param(
        [Parameter(Mandatory = $true)]
        [string]$AccountSid,
        [Parameter(Mandatory = $true)]
        [string[]]$Privileges
    )

    if (-not ('GreedyBackup.ServicePrivilegeGrant' -as [type])) {
        $source = @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace GreedyBackup
{
    public static class ServicePrivilegeGrant
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LSA_UNICODE_STRING
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LSA_OBJECT_ATTRIBUTES
        {
            public int Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;
            public uint Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        private const uint POLICY_CREATE_ACCOUNT = 0x00000010;
        private const uint POLICY_LOOKUP_NAMES = 0x00000800;
        private const uint STATUS_SUCCESS = 0;
        private const uint STATUS_OBJECT_NAME_EXISTS = 0x40000000;

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern uint LsaOpenPolicy(
            IntPtr systemName,
            ref LSA_OBJECT_ATTRIBUTES objectAttributes,
            uint desiredAccess,
            out IntPtr policyHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern uint LsaAddAccountRights(
            IntPtr policyHandle,
            IntPtr accountSid,
            [In] LSA_UNICODE_STRING[] userRights,
            uint countOfRights);

        [DllImport("advapi32.dll")]
        private static extern uint LsaNtStatusToWinError(uint status);

        [DllImport("advapi32.dll")]
        private static extern uint LsaClose(IntPtr policyHandle);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ConvertStringSidToSid(string stringSid, out IntPtr sid);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr handle);

        public static void Grant(string accountSid, string[] privileges)
        {
            IntPtr sid = IntPtr.Zero;
            IntPtr policy = IntPtr.Zero;
            LSA_UNICODE_STRING[] rights = null;
            IntPtr[] buffers = null;
            try
            {
                if (!ConvertStringSidToSid(accountSid, out sid))
                {
                    int code = Marshal.GetLastWin32Error();
                    throw new Win32Exception(code, "ConvertStringSidToSid failed: " + new Win32Exception(code).Message);
                }

                LSA_OBJECT_ATTRIBUTES attributes = new LSA_OBJECT_ATTRIBUTES();
                attributes.Length = Marshal.SizeOf(typeof(LSA_OBJECT_ATTRIBUTES));
                uint status = LsaOpenPolicy(
                    IntPtr.Zero,
                    ref attributes,
                    POLICY_CREATE_ACCOUNT | POLICY_LOOKUP_NAMES,
                    out policy);
                if (status != STATUS_SUCCESS)
                {
                    int code = (int)LsaNtStatusToWinError(status);
                    throw new Win32Exception(code, "LsaOpenPolicy failed: " + new Win32Exception(code).Message);
                }

                rights = new LSA_UNICODE_STRING[privileges.Length];
                buffers = new IntPtr[privileges.Length];
                for (int i = 0; i < privileges.Length; i++)
                {
                    buffers[i] = Marshal.StringToHGlobalUni(privileges[i]);
                    rights[i].Length = (ushort)(privileges[i].Length * 2);
                    rights[i].MaximumLength = (ushort)((privileges[i].Length + 1) * 2);
                    rights[i].Buffer = buffers[i];
                }

                status = LsaAddAccountRights(policy, sid, rights, (uint)privileges.Length);
                if (status != STATUS_SUCCESS && status != STATUS_OBJECT_NAME_EXISTS)
                {
                    int code = (int)LsaNtStatusToWinError(status);
                    throw new Win32Exception(code, "LsaAddAccountRights failed: " + new Win32Exception(code).Message);
                }
            }
            finally
            {
                if (buffers != null)
                {
                    for (int i = 0; i < buffers.Length; i++)
                    {
                        if (buffers[i] != IntPtr.Zero)
                        {
                            Marshal.FreeHGlobal(buffers[i]);
                        }
                    }
                }
                if (sid != IntPtr.Zero)
                {
                    LocalFree(sid);
                }
                if (policy != IntPtr.Zero)
                {
                    LsaClose(policy);
                }
            }
        }
    }
}
'@
        Add-Type -TypeDefinition $source -Language CSharp
    }

    [GreedyBackup.ServicePrivilegeGrant]::Grant($AccountSid, $Privileges)
}
