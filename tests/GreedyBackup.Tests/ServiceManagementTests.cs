using System.Diagnostics;
using System.Security.Principal;
using GreedyBackup.ServiceManagement;

namespace GreedyBackup.Tests;

public sealed class ServiceManagementTests
{
    [Fact]
    public async Task Install_PassesExecutableAccountAndClientUser()
    {
        using var temp = new TempDir();
        var layout = CreateCompleteLayout(temp);
        var runner = new FakeScriptRunner();
        var manager = new ServiceManager(new FakeStatusProvider(), runner, layout, @"CONTOSO\alice");

        var result = await manager.InstallAsync(ServiceAccount.BackupService);

        Assert.True(result.Succeeded);
        Assert.Equal(layout.InstallScriptPath, runner.ScriptPath);
        Assert.Equal(
            new[]
            {
                "-ServiceExe", layout.ServiceExePath,
                "-Account", "BackupService",
                "-ClientUser", @"CONTOSO\alice",
                "-ServiceName", "GreedyBackupService",
            },
            runner.Arguments.ToArray());
        Assert.DoesNotContain("-AddCurrentUser", runner.Arguments);
    }

    [Theory]
    [InlineData(ServiceAccount.LocalSystem, "LocalSystem")]
    [InlineData(ServiceAccount.BackupService, "BackupService")]
    [InlineData(ServiceAccount.WindowsUser, "WindowsUser")]
    public void ServiceAccount_MapsToInstallerScriptValue(ServiceAccount account, string expected)
    {
        Assert.Equal(expected, account.ToScriptValue());
    }

    [Fact]
    public async Task Install_WindowsUser_AsksScriptForCredentialPrompt()
    {
        using var temp = new TempDir();
        var layout = CreateCompleteLayout(temp);
        var runner = new FakeScriptRunner();
        var manager = new ServiceManager(new FakeStatusProvider(), runner, layout, @"CONTOSO\alice");

        var result = await manager.InstallAsync(ServiceAccount.WindowsUser);

        Assert.True(result.Succeeded);
        Assert.Equal(
            new[]
            {
                "-ServiceExe", layout.ServiceExePath,
                "-Account", "WindowsUser",
                "-ClientUser", @"CONTOSO\alice",
                "-ServiceName", "GreedyBackupService",
            },
            runner.Arguments.ToArray());
    }

    [Fact]
    public async Task Start_UsesStartActionOfControlScript()
    {
        using var temp = new TempDir();
        var layout = CreateCompleteLayout(temp);
        var runner = new FakeScriptRunner();
        var manager = new ServiceManager(new FakeStatusProvider(), runner, layout, @"CONTOSO\alice");

        var result = await manager.StartAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(layout.ControlScriptPath, runner.ScriptPath);
        Assert.Equal(
            new[] { "-Action", "Start", "-ServiceName", "GreedyBackupService" },
            runner.Arguments.ToArray());
    }

    [Fact]
    public async Task Stop_UsesStopActionOfControlScript()
    {
        using var temp = new TempDir();
        var layout = CreateCompleteLayout(temp);
        var runner = new FakeScriptRunner();
        var manager = new ServiceManager(new FakeStatusProvider(), runner, layout, @"CONTOSO\alice");

        var result = await manager.StopAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(layout.ControlScriptPath, runner.ScriptPath);
        Assert.Equal(
            new[] { "-Action", "Stop", "-ServiceName", "GreedyBackupService" },
            runner.Arguments.ToArray());
    }

    [Fact]
    public async Task Uninstall_UsesUninstallScriptAndKeepsData()
    {
        using var temp = new TempDir();
        var layout = CreateCompleteLayout(temp);
        var runner = new FakeScriptRunner();
        var manager = new ServiceManager(new FakeStatusProvider(), runner, layout, @"CONTOSO\alice");

        var result = await manager.UninstallAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(layout.UninstallScriptPath, runner.ScriptPath);
        Assert.Equal(
            new[] { "-ServiceName", "GreedyBackupService" },
            runner.Arguments.ToArray());
        Assert.DoesNotContain("-RemoveData", runner.Arguments);
        Assert.DoesNotContain("-RemoveGroup", runner.Arguments);
    }

    [Fact]
    public async Task Authorize_PassesGroupAndOriginalClientUser()
    {
        using var temp = new TempDir();
        var layout = CreateCompleteLayout(temp);
        var runner = new FakeScriptRunner();
        var manager = new ServiceManager(new FakeStatusProvider(), runner, layout, @"CONTOSO\alice");

        var result = await manager.AuthorizeCurrentUserAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(layout.GrantAccessScriptPath, runner.ScriptPath);
        Assert.Equal(
            new[] { "-GroupName", "GreedyBackupUsers", "-UserName", @"CONTOSO\alice" },
            runner.Arguments.ToArray());
    }

    [Fact]
    public async Task Operations_PropagateCancelledResult()
    {
        using var temp = new TempDir();
        var layout = CreateCompleteLayout(temp);
        var runner = new FakeScriptRunner { Result = ServiceOperationResult.Cancelled() };
        var manager = new ServiceManager(new FakeStatusProvider(), runner, layout, @"CONTOSO\alice");

        var result = await manager.StartAsync();

        Assert.True(result.WasCancelled);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Operations_WithMissingFiles_FailWithoutRunningScript()
    {
        using var temp = new TempDir();
        var layout = new ServiceLayout(temp.Combine("missing", "GreedyBackup.Service.exe"), temp.Combine("missing", "scripts"));
        var runner = new FakeScriptRunner();
        var manager = new ServiceManager(new FakeStatusProvider(), runner, layout, @"CONTOSO\alice");

        var results = new[]
        {
            await manager.InstallAsync(ServiceAccount.LocalSystem),
            await manager.StartAsync(),
            await manager.StopAsync(),
            await manager.UninstallAsync(),
            await manager.AuthorizeCurrentUserAsync(),
        };

        Assert.All(results, r => Assert.Equal(ServiceOperationStatus.Failed, r.Status));
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public void GetStatus_DelegatesToStatusProvider()
    {
        using var temp = new TempDir();
        var layout = CreateCompleteLayout(temp);
        var provider = new FakeStatusProvider { Status = new ServiceStatus(WindowsServiceState.Stopped) };
        var manager = new ServiceManager(provider, new FakeScriptRunner(), layout, @"CONTOSO\alice");

        var status = manager.GetStatus();

        Assert.Equal(WindowsServiceState.Stopped, status.State);
        Assert.Equal("GreedyBackupService", provider.RequestedServiceName);
    }

    [Fact]
    public void ServiceLayout_DiscoversInstalledLayout()
    {
        using var temp = new TempDir();
        var clientDirectory = temp.Combine("app", "Client");
        Directory.CreateDirectory(clientDirectory);
        var serviceExe = temp.Write(@"app\Service\GreedyBackup.Service.exe", "stub");
        WriteScripts(temp, @"app\scripts");

        var layout = ServiceLayout.Discover(clientDirectory);

        Assert.True(layout.IsComplete);
        Assert.Equal(Path.GetFullPath(serviceExe), layout.ServiceExePath);
        Assert.Equal(Path.GetFullPath(temp.Combine("app", "scripts")), layout.ScriptsDirectory);
    }

    [Fact]
    public void ServiceLayout_DiscoversDevelopmentBuildInRepository()
    {
        using var temp = new TempDir();
        temp.Write("GreedyBackup.sln", "stub");
        var clientDirectory = temp.Combine("src", "GreedyBackup.Client", "bin", "Release", "net8.0-windows");
        Directory.CreateDirectory(clientDirectory);
        var serviceExe = temp.Write(@"src\GreedyBackup.Service\bin\Release\net8.0-windows\GreedyBackup.Service.exe", "stub");
        WriteScripts(temp, @"installer\scripts");

        var layout = ServiceLayout.Discover(clientDirectory);

        Assert.True(layout.IsComplete);
        Assert.Equal(Path.GetFullPath(serviceExe), layout.ServiceExePath);
        Assert.Equal(Path.GetFullPath(temp.Combine("installer", "scripts")), layout.ScriptsDirectory);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData(@"C:\Program Files\GreedyBackup\scripts\install-service.ps1", "\"C:\\Program Files\\GreedyBackup\\scripts\\install-service.ps1\"")]
    [InlineData("a b\\", "\"a b\\\\\"")]
    [InlineData("a\"b c", "\"a\\\"b c\"")]
    [InlineData("", "\"\"")]
    public void QuoteArgument_FollowsWindowsCommandLineRules(string value, string expected)
    {
        Assert.Equal(expected, ElevatedPowerShellScriptRunner.QuoteArgument(value));
    }

    [Fact]
    public void BuildArguments_IncludesElevationIndependentPowerShellFlagsResultFile()
    {
        var arguments = ElevatedPowerShellScriptRunner.BuildArguments(
            @"C:\Program Files\GreedyBackup\scripts\install-service.ps1",
            new[]
            {
                "-ServiceExe", @"C:\Program Files\GreedyBackup\Service\GreedyBackup.Service.exe",
                "-ClientUser", @"CONTOSO\alice",
            },
            @"C:\Users\A B\result.json");

        Assert.Equal(
            "-NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File " +
            "\"C:\\Program Files\\GreedyBackup\\scripts\\install-service.ps1\" " +
            "-ServiceExe \"C:\\Program Files\\GreedyBackup\\Service\\GreedyBackup.Service.exe\" " +
            "-ClientUser CONTOSO\\alice -ResultFile \"C:\\Users\\A B\\result.json\"",
            arguments);
    }

    [Theory]
    [InlineData(1u, WindowsServiceState.Stopped)]
    [InlineData(2u, WindowsServiceState.StartPending)]
    [InlineData(3u, WindowsServiceState.StopPending)]
    [InlineData(4u, WindowsServiceState.Running)]
    [InlineData(5u, WindowsServiceState.ContinuePending)]
    [InlineData(6u, WindowsServiceState.PausePending)]
    [InlineData(7u, WindowsServiceState.Paused)]
    [InlineData(99u, WindowsServiceState.Unknown)]
    public void WindowsServiceStatusProvider_MapsScmStates(uint scmState, WindowsServiceState expected)
    {
        Assert.Equal(expected, WindowsServiceStatusProvider.MapState(scmState));
    }

    [Fact]
    public void WindowsServiceStatusProvider_NonexistentService_IsNotInstalled()
    {
        var name = "GreedyBackup.Tests.Missing." + Guid.NewGuid().ToString("N");

        var status = new WindowsServiceStatusProvider().GetStatus(name);

        Assert.Equal(WindowsServiceState.NotInstalled, status.State);
    }

    [Fact]
    public void WindowsServiceStatusProvider_ExistingWindowsService_ReturnsInstalledState()
    {
        var status = new WindowsServiceStatusProvider().GetStatus("EventLog");

        Assert.True(status.IsInstalled, $"State={status.State}, Error={status.ErrorMessage}");
        Assert.NotEqual(WindowsServiceState.Unknown, status.State);
    }

    [Fact]
    public void LocalGroupMembership_MissingGroup_ReturnsNoMembers()
    {
        var groupName = "GreedyBackup.Tests.Missing." + Guid.NewGuid().ToString("N");

        Assert.Empty(LocalGroupMembership.GetMemberSids(groupName));
        Assert.Equal(string.Empty, LocalGroupMembership.GetMemberSignature(groupName));
    }

    [Fact]
    public void LocalGroupMembership_ConfiguredGroup_EnumeratesDirectMembers()
    {
        const string groupName = "GreedyBackupUsers";
        try
        {
            _ = new NTAccount(groupName).Translate(typeof(SecurityIdentifier));
        }
        catch (IdentityNotMappedException)
        {
            // The group is created by service installation; nothing to enumerate on a clean machine.
            return;
        }

        var members = LocalGroupMembership.GetMemberSids(groupName);

        Assert.NotEmpty(members);
    }

    [Fact]
    public void ServiceStatus_IsInstalledCoversAllScmStatesExceptMissingAndUnknown()
    {
        Assert.False(new ServiceStatus(WindowsServiceState.NotInstalled).IsInstalled);
        Assert.False(new ServiceStatus(WindowsServiceState.Unknown).IsInstalled);
        Assert.True(new ServiceStatus(WindowsServiceState.Stopped).IsInstalled);
        Assert.True(new ServiceStatus(WindowsServiceState.Running).IsInstalled);
        Assert.True(new ServiceStatus(WindowsServiceState.Paused).IsInstalled);
    }

    private static ServiceLayout CreateCompleteLayout(TempDir temp)
    {
        var serviceExe = temp.Write(@"app\Service\GreedyBackup.Service.exe", "stub");
        var scriptsDirectory = temp.Combine("scripts");
        WriteScripts(temp, "scripts");
        return new ServiceLayout(serviceExe, scriptsDirectory);
    }

    private static void WriteScripts(TempDir temp, string relativeDirectory)
    {
        foreach (var name in new[]
                 {
                     ServiceLayout.InstallScriptName,
                     ServiceLayout.UninstallScriptName,
                     ServiceLayout.ControlScriptName,
                     ServiceLayout.GrantAccessScriptName,
                     ServiceLayout.CommonScriptName,
                 })
        {
            temp.Write(Path.Combine(relativeDirectory, name), "# stub");
        }
    }

    private sealed class FakeStatusProvider : IServiceStatusProvider
    {
        public ServiceStatus Status { get; set; } = new(WindowsServiceState.NotInstalled);
        public string? RequestedServiceName { get; private set; }

        public ServiceStatus GetStatus(string serviceName)
        {
            RequestedServiceName = serviceName;
            return Status;
        }
    }

    private sealed class FakeScriptRunner : IServiceScriptRunner
    {
        public string? ScriptPath { get; private set; }
        public IReadOnlyList<string> Arguments { get; private set; } = Array.Empty<string>();
        public ServiceOperationResult Result { get; set; } = ServiceOperationResult.Success();
        public int Calls { get; private set; }

        public Task<ServiceOperationResult> RunAsync(
            string scriptPath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            ScriptPath = scriptPath;
            Arguments = arguments.ToList();
            return Task.FromResult(Result);
        }
    }
}

public sealed class InstallerDefinitionTests
{
    [Fact]
    public void Installer_OnlyLaysOutFilesAndDoesNotRegisterOrStartService()
    {
        var repoRoot = ServiceLayout.FindRepositoryRoot(AppContext.BaseDirectory);
        Assert.NotNull(repoRoot);
        var issPath = Path.Combine(repoRoot!, "installer", "GreedyBackup.iss");
        var iss = File.ReadAllText(issPath);

        var runSection = Section(iss, "[Run]");
        var filesSection = Section(iss, "[Files]");
        var uninstallRunSection = Section(iss, "[UninstallRun]");

        Assert.DoesNotContain("install-service.ps1", runSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("GetServiceAccount", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("RegisteringService", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AccountPage", iss, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("{app}\\Client", runSection);
        Assert.Contains("scripts\\*.ps1", filesSection);
        Assert.Contains("staging\\service\\*", filesSection);
        Assert.Contains("staging\\client\\*", filesSection);
        Assert.Contains("uninstall-service.ps1", uninstallRunSection, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MaintenanceScripts_AreUtf8WithBomForWindowsPowerShell51()
    {
        var repoRoot = ServiceLayout.FindRepositoryRoot(AppContext.BaseDirectory);
        Assert.NotNull(repoRoot);
        var scriptsDirectory = Path.Combine(repoRoot!, "installer", "scripts");
        var scripts = Directory.GetFiles(scriptsDirectory, "*.ps1")
            .Append(Path.Combine(repoRoot!, "installer", "build.ps1"))
            .Append(Path.Combine(repoRoot!, "installer", "GreedyBackup.iss"))
            .ToArray();

        Assert.NotEmpty(scripts);
        foreach (var script in scripts)
        {
            var bytes = File.ReadAllBytes(script);
            Assert.True(bytes.Length >= 3, $"Script is empty: {script}");
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        }
    }

    [Fact]
    public async Task CommonNativeHelper_DoesNotThrowOnNativeStderrUnderWindowsPowerShell51()
    {
        var repoRoot = ServiceLayout.FindRepositoryRoot(AppContext.BaseDirectory);
        Assert.NotNull(repoRoot);
        var commonScript = Path.Combine(repoRoot!, "installer", "scripts", ServiceLayout.CommonScriptName);
        using var temp = new TempDir();
        var escapedCommon = commonScript.Replace("'", "''");
        var missingGroup = "GreedyBackup.Tests.Missing." + Guid.NewGuid().ToString("N");
        var testScript = temp.Write("check-native.ps1", string.Join('\n', new[]
        {
            "$ErrorActionPreference = 'Stop'",
            ". '" + escapedCommon + "'",
            "$result = Invoke-NativeCommand -FilePath 'net.exe' -Arguments @('localgroup', '" + missingGroup + "')",
            "if ($result.ExitCode -eq 0) { Write-Output 'UNEXPECTED_SUCCESS'; exit 2 }",
            "Write-Output ('EXIT=' + $result.ExitCode)",
            "exit 0",
        }));
        var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var processInfo = new ProcessStartInfo(powerShell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{testScript}\"",
        };

        using var process = Process.Start(processInfo);
        Assert.NotNull(process);
        var stdoutTask = process!.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await stdoutTask;
        var error = await stderrTask;

        Assert.True(process.ExitCode == 0, $"Exit={process.ExitCode}\nSTDOUT={output}\nSTDERR={error}");
        Assert.Contains("EXIT=", output);
        Assert.DoesNotContain("UNEXPECTED_SUCCESS", output);
    }

    [Fact]
    public async Task CommonPrivilegeHelper_CompilesAndRejectsInvalidSidUnderWindowsPowerShell51()
    {
        var repoRoot = ServiceLayout.FindRepositoryRoot(AppContext.BaseDirectory);
        Assert.NotNull(repoRoot);
        var commonScript = Path.Combine(repoRoot!, "installer", "scripts", ServiceLayout.CommonScriptName);
        using var temp = new TempDir();
        var escapedCommon = commonScript.Replace("'", "''");
        var testScript = temp.Write("check-privilege-helper.ps1", string.Join('\n', new[]
        {
            "$ErrorActionPreference = 'Stop'",
            ". '" + escapedCommon + "'",
            "try {",
            "    Grant-AccountPrivileges -AccountSid 'not-a-sid' -Privileges @('SeBackupPrivilege')",
            "    Write-Output 'UNEXPECTED_SUCCESS'",
            "    exit 2",
            "} catch {",
            "    Write-Output ('ERROR=' + $_.Exception.Message)",
            "    exit 0",
            "}",
        }));
        var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var processInfo = new ProcessStartInfo(powerShell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{testScript}\"",
        };

        using var process = Process.Start(processInfo);
        Assert.NotNull(process);
        var stdoutTask = process!.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await stdoutTask;
        var error = await stderrTask;

        Assert.True(process.ExitCode == 0, $"Exit={process.ExitCode}\nSTDOUT={output}\nSTDERR={error}");
        Assert.Contains("ConvertStringSidToSid failed", output);
        Assert.DoesNotContain("UNEXPECTED_SUCCESS", output);
    }

    [Fact]
    public void InstallScript_GrantsRequiredPrivilegesBeforeScPrivsAndStart()
    {
        var repoRoot = ServiceLayout.FindRepositoryRoot(AppContext.BaseDirectory);
        Assert.NotNull(repoRoot);
        var scriptsDirectory = Path.Combine(repoRoot!, "installer", "scripts");
        var installScript = File.ReadAllText(Path.Combine(scriptsDirectory, "install-service.ps1"));
        var commonScript = File.ReadAllText(Path.Combine(scriptsDirectory, ServiceLayout.CommonScriptName));

        var grant = installScript.IndexOf("Grant-AccountPrivileges -AccountSid", StringComparison.Ordinal);
        var markRequired = installScript.IndexOf("@('privs', $ServiceName", StringComparison.Ordinal);
        var start = installScript.IndexOf("@('start', $ServiceName", StringComparison.Ordinal);

        Assert.True(grant >= 0, "install-service.ps1 must grant privileges to the service account SID.");
        Assert.True(markRequired > grant, "Privileges must be granted before sc.exe privs marks them as required.");
        Assert.True(start > markRequired, "The service must start only after privileges have been granted.");
        Assert.Contains("function Grant-AccountPrivileges", commonScript);
        Assert.Contains("LsaAddAccountRights", commonScript);
    }

    [Fact]
    public void InstallScript_SupportsWindowsUserWithCredentialPromptAndNewService()
    {
        var repoRoot = ServiceLayout.FindRepositoryRoot(AppContext.BaseDirectory);
        Assert.NotNull(repoRoot);
        var scriptsDirectory = Path.Combine(repoRoot!, "installer", "scripts");
        var installScript = File.ReadAllText(Path.Combine(scriptsDirectory, "install-service.ps1"));
        var commonScript = File.ReadAllText(Path.Combine(scriptsDirectory, ServiceLayout.CommonScriptName));

        Assert.Contains("'WindowsUser'", installScript);
        Assert.Contains("Get-Credential", installScript);
        Assert.Contains("New-Service", installScript);
        Assert.Contains("-Credential $Credential", installScript);
        Assert.Contains("SeServiceLogonRight", installScript);
        Assert.Contains("function Get-AccountSid", commonScript);
        Assert.True(
            installScript.IndexOf("Get-Credential", StringComparison.Ordinal)
            < installScript.IndexOf("New-Service -Name $ServiceName", StringComparison.Ordinal),
            "Credentials must be requested before the service is created.");
    }

    private static string Section(string text, string header)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.Trim().Equals(header, StringComparison.OrdinalIgnoreCase));
        Assert.True(start >= 0, $"Section {header} not found.");
        var result = new List<string>();
        for (var i = start + 1; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith('['))
            {
                break;
            }
            result.Add(lines[i]);
        }
        return string.Join('\n', result);
    }
}
