namespace GreedyBackup.ServiceManagement;

/// <summary>
/// Locates the service payload, the maintenance PowerShell scripts and the current client user.
/// Works both for the installed layout ({app}\Client, {app}\Service, {app}\scripts) and for a
/// development build inside the repository (src\...\bin\Debug, installer\scripts).
/// </summary>
public sealed class ServiceLayout
{
    public const string ServiceExeName = "GreedyBackup.Service.exe";
    public const string InstallScriptName = "install-service.ps1";
    public const string UninstallScriptName = "uninstall-service.ps1";
    public const string ControlScriptName = "service-control.ps1";
    public const string GrantAccessScriptName = "grant-service-access.ps1";
    public const string CommonScriptName = "service-common.ps1";

    public ServiceLayout(string serviceExePath, string scriptsDirectory)
    {
        ServiceExePath = Path.GetFullPath(serviceExePath);
        ScriptsDirectory = Path.GetFullPath(scriptsDirectory);
    }

    public string ServiceExePath { get; }
    public string ScriptsDirectory { get; }
    public string ServiceDirectory => Path.GetDirectoryName(ServiceExePath) ?? string.Empty;
    public string InstallScriptPath => Path.Combine(ScriptsDirectory, InstallScriptName);
    public string UninstallScriptPath => Path.Combine(ScriptsDirectory, UninstallScriptName);
    public string ControlScriptPath => Path.Combine(ScriptsDirectory, ControlScriptName);
    public string GrantAccessScriptPath => Path.Combine(ScriptsDirectory, GrantAccessScriptName);
    public string CommonScriptPath => Path.Combine(ScriptsDirectory, CommonScriptName);

    public bool HasServiceExe => File.Exists(ServiceExePath);
    public bool HasCommonScript => File.Exists(CommonScriptPath);
    public bool CanInstall => HasServiceExe && File.Exists(InstallScriptPath) && HasCommonScript;
    public bool CanControl => File.Exists(ControlScriptPath) && HasCommonScript;
    public bool CanUninstall => File.Exists(UninstallScriptPath) && HasCommonScript;
    public bool CanAuthorize => File.Exists(GrantAccessScriptPath) && HasCommonScript;
    public bool IsComplete => CanInstall && CanControl && CanUninstall && CanAuthorize;

    public IReadOnlyList<string> MissingFiles
    {
        get
        {
            var missing = new List<string>();
            if (!HasServiceExe) missing.Add(ServiceExeName);
            if (!File.Exists(InstallScriptPath)) missing.Add(InstallScriptName);
            if (!File.Exists(UninstallScriptPath)) missing.Add(UninstallScriptName);
            if (!File.Exists(ControlScriptPath)) missing.Add(ControlScriptName);
            if (!File.Exists(GrantAccessScriptPath)) missing.Add(GrantAccessScriptName);
            if (!HasCommonScript) missing.Add(CommonScriptName);
            return missing;
        }
    }

    public static ServiceLayout Discover(string? baseDirectory = null)
    {
        var baseDir = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Directory.GetParent(baseDir)?.FullName;
        var candidates = new List<ServiceLayout>();

        var overrideExe = Environment.GetEnvironmentVariable("GREEDYBACKUP_SERVICE_EXE");
        var overrideScripts = Environment.GetEnvironmentVariable("GREEDYBACKUP_SERVICE_SCRIPTS");
        if (!string.IsNullOrWhiteSpace(overrideExe) || !string.IsNullOrWhiteSpace(overrideScripts))
        {
            var fallbackRoot = parent ?? baseDir;
            candidates.Add(new ServiceLayout(
                string.IsNullOrWhiteSpace(overrideExe) ? Path.Combine(fallbackRoot, "Service", ServiceExeName) : overrideExe,
                string.IsNullOrWhiteSpace(overrideScripts) ? Path.Combine(fallbackRoot, "scripts") : overrideScripts));
        }

        if (parent is not null)
        {
            // Installed layout: <app>\Client\GreedyBackup.Client.exe, <app>\Service\..., <app>\scripts\...
            candidates.Add(new ServiceLayout(
                Path.Combine(parent, "Service", ServiceExeName),
                Path.Combine(parent, "scripts")));
        }

        var repoRoot = FindRepositoryRoot(baseDir);
        if (repoRoot is not null)
        {
            var scriptsDirectory = Path.Combine(repoRoot, "installer", "scripts");
            var configurations = new List<string>();
            var detected = DetectConfiguration(baseDir);
            if (detected is not null)
            {
                configurations.Add(detected);
            }
            foreach (var configuration in new[] { "Release", "Debug" })
            {
                if (!configurations.Contains(configuration, StringComparer.OrdinalIgnoreCase))
                {
                    configurations.Add(configuration);
                }
            }

            foreach (var configuration in configurations)
            {
                var output = Path.Combine(repoRoot, "src", "GreedyBackup.Service", "bin", configuration);
                candidates.Add(new ServiceLayout(
                    Path.Combine(output, "net8.0-windows", ServiceExeName),
                    scriptsDirectory));
                candidates.Add(new ServiceLayout(
                    Path.Combine(output, "net8.0-windows", "win-x64", ServiceExeName),
                    scriptsDirectory));
            }
        }

        if (candidates.Count == 0)
        {
            candidates.Add(new ServiceLayout(
                Path.Combine(baseDir, "Service", ServiceExeName),
                Path.Combine(baseDir, "scripts")));
        }

        return candidates.FirstOrDefault(c => c.IsComplete)
            ?? candidates.FirstOrDefault(c => c.HasServiceExe)
            ?? candidates[0];
    }

    public static string? FindRepositoryRoot(string startDirectory)
    {
        var dir = new DirectoryInfo(startDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GreedyBackup.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return null;
    }

    private static string? DetectConfiguration(string baseDirectory)
    {
        var segments = baseDirectory.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments.Reverse())
        {
            if (segment.Equals("Release", StringComparison.OrdinalIgnoreCase)) return "Release";
            if (segment.Equals("Debug", StringComparison.OrdinalIgnoreCase)) return "Debug";
        }
        return null;
    }
}
