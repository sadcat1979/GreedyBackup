using System.Diagnostics;
using System.Text;

namespace GreedyBackup.Core.Archivers;

/// <summary>Runs 7za.exe as an external process with redirected streams.</summary>
public sealed class DefaultSevenZipProcessRunner : ISevenZipProcessRunner
{
    public async Task<ProcessRunResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        string? stdinContent,
        Action<string>? onStdoutChunk,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (!string.IsNullOrEmpty(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }
        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        var stdOut = new StringBuilder();
        var stdErr = new StringBuilder();
        var lockObj = new object();
        var cancelled = false;

        process.Start();

        // Feed the password (if any) to stdin, then close it so 7-Zip sees EOF after reading.
        _ = Task.Run(async () =>
        {
            try
            {
                if (!string.IsNullOrEmpty(stdinContent))
                {
                    await process.StandardInput.WriteAsync(stdinContent);
                    await process.StandardInput.FlushAsync();
                }
            }
            catch (IOException)
            {
                // 7-Zip may close stdin early when no password is required.
            }
            finally
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                }
            }
        });

        var readOut = Task.Run(async () =>
        {
            var buffer = new char[4096];
            while (true)
            {
                int read;
                try
                {
                    read = await process.StandardOutput.ReadAsync(buffer.AsMemory());
                }
                catch (Exception)
                {
                    break;
                }
                if (read <= 0)
                {
                    break;
                }
                var text = new string(buffer, 0, read);
                lock (lockObj)
                {
                    stdOut.Append(text);
                }
                onStdoutChunk?.Invoke(text);
            }
        });

        var readErr = Task.Run(async () =>
        {
            var buffer = new char[4096];
            while (true)
            {
                int read;
                try
                {
                    read = await process.StandardError.ReadAsync(buffer.AsMemory());
                }
                catch (Exception)
                {
                    break;
                }
                if (read <= 0)
                {
                    break;
                }
                lock (lockObj)
                {
                    stdErr.Append(new string(buffer, 0, read));
                }
            }
        });

        using var reg = ct.Register(() =>
        {
            cancelled = true;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (Exception)
            {
                // Best effort kill.
            }
        });

        try
        {
            await process.WaitForExitAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // WaitForExit can throw if the process was killed; that is expected on cancel.
        }

        try
        {
            await Task.WhenAll(readOut, readErr);
        }
        catch (Exception)
        {
            // Ignore read errors after kill.
        }

        int exitCode;
        try
        {
            exitCode = process.HasExited ? process.ExitCode : -1;
        }
        catch
        {
            exitCode = -1;
        }

        string outText, errText;
        lock (lockObj)
        {
            outText = stdOut.ToString();
            errText = stdErr.ToString();
        }

        return new ProcessRunResult
        {
            ExitCode = cancelled ? -1 : exitCode,
            StdOut = outText,
            StdErr = errText,
            Cancelled = cancelled,
        };
    }
}
