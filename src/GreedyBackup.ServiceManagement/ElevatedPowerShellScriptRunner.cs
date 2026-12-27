using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GreedyBackup.ServiceManagement;

public interface IServiceScriptRunner
{
    Task<ServiceOperationResult> RunAsync(string scriptPath, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs one of the maintenance scripts with a UAC elevation prompt. The elevated PowerShell
/// process cannot redirect its output, so the script writes a small JSON result file instead.
/// </summary>
public sealed class ElevatedPowerShellScriptRunner : IServiceScriptRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed class ScriptResult
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
    }

    public async Task<ServiceOperationResult> RunAsync(
        string scriptPath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(scriptPath))
        {
            return ServiceOperationResult.Failed($"Script not found: {scriptPath}");
        }

        var resultFile = Path.Combine(Path.GetTempPath(), $"greedybackup-service-{Guid.NewGuid():N}.json");
        try
        {
            var processInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = BuildArguments(scriptPath, arguments, resultFile),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };

            Process? process;
            try
            {
                process = Process.Start(processInfo);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // ERROR_CANCELLED: the user declined the UAC prompt.
                return ServiceOperationResult.Cancelled();
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
            {
                return ServiceOperationResult.Failed($"Cannot start elevated PowerShell: {ex.Message}");
            }

            if (process is null)
            {
                return ServiceOperationResult.Failed("Cannot start elevated PowerShell.");
            }

            int exitCode;
            using (process)
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                exitCode = process.ExitCode;
            }

            ScriptResult? parsed = null;
            if (File.Exists(resultFile))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(resultFile, cancellationToken).ConfigureAwait(false);
                    parsed = JsonSerializer.Deserialize<ScriptResult>(json, JsonOptions);
                }
                catch
                {
                    // Fall back to the exit code below.
                }
            }

            if (exitCode == 0 && (parsed is null || parsed.Success))
            {
                return ServiceOperationResult.Success();
            }

            var message = parsed?.Message;
            if (string.IsNullOrWhiteSpace(message))
            {
                message = exitCode == 0
                    ? "The operation did not complete successfully."
                    : $"PowerShell exited with code {exitCode}.";
            }
            return ServiceOperationResult.Failed(message, exitCode);
        }
        finally
        {
            try
            {
                File.Delete(resultFile);
            }
            catch
            {
                // Best effort cleanup of the temporary result file.
            }
        }
    }

    public static string BuildArguments(string scriptPath, IReadOnlyList<string> arguments, string? resultFile = null)
    {
        var parts = new List<string>
        {
            "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass",
            "-WindowStyle", "Hidden", "-File", QuoteArgument(scriptPath),
        };
        foreach (var argument in arguments)
        {
            parts.Add(QuoteArgument(argument));
        }
        if (!string.IsNullOrEmpty(resultFile))
        {
            parts.Add("-ResultFile");
            parts.Add(QuoteArgument(resultFile));
        }
        return string.Join(' ', parts);
    }

    /// <summary>Quotes one argument using the Windows CommandLineToArgvW rules.</summary>
    public static string QuoteArgument(string value)
    {
        if (value.Length == 0)
        {
            return "\"\"";
        }
        if (!value.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            return value;
        }

        var builder = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in value)
        {
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                builder.Append('\\', backslashes * 2 + 1);
                builder.Append('"');
                backslashes = 0;
            }
            else
            {
                builder.Append('\\', backslashes);
                backslashes = 0;
                builder.Append(c);
            }
        }
        builder.Append('\\', backslashes * 2);
        builder.Append('"');
        return builder.ToString();
    }
}
