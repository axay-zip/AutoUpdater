using System.Diagnostics;
using System.Text;
using AutoUpdater.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Core.Execution;

/// <summary>
/// Runs an external tool with UseShellExecute=false and ArgumentList (no shell, no string concatenation),
/// streams output lines, honours cancellation (kills the whole process tree) and a timeout.
/// </summary>
public sealed class ProcessRunner(ILogger<ProcessRunner> logger) : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(request.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = request.WorkingDirectory ?? Environment.CurrentDirectory,
        };
        foreach (var arg in request.Arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        logger.LogInformation("Running {File} {Args}", Path.GetFileName(request.FileName), string.Join(' ', request.Arguments));

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => OnLine(e.Data, stdout);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data, stderr);

        void OnLine(string? line, StringBuilder sink)
        {
            if (line is null)
            {
                return;
            }

            lock (sink)
            {
                sink.AppendLine(line);
            }

            request.OnOutputLine?.Invoke(line);
        }

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = new CancellationTokenSource(request.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            timedOut = true;
        }

        // Ensure async output readers drained.
        if (!timedOut)
        {
            process.WaitForExit();
        }

        var exit = timedOut ? -1 : process.ExitCode;
        logger.LogInformation("{File} exited with {Exit} (timedOut={TimedOut})", Path.GetFileName(request.FileName), exit, timedOut);
        return new ProcessResult(exit, stdout.ToString(), stderr.ToString(), timedOut);
    }

    public string? FindExecutable(string name)
    {
        if (Path.IsPathRooted(name))
        {
            return File.Exists(name) ? name : null;
        }

        var exts = Path.HasExtension(name) ? new[] { string.Empty } : new[] { ".exe", ".cmd", ".bat" };
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in exts)
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), name + ext);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // Malformed PATH entry: ignore.
                }
            }
        }

        return null;
    }

    private void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to stop process");
        }
    }
}
