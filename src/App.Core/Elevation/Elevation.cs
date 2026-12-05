using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Core.Elevation;

/// <summary>
/// The ONLY operations the elevated worker will perform. There is no "run arbitrary command" operation:
/// each handler validates its own arguments against a strict allow-list format.
/// </summary>
public enum ElevatedOperation
{
    CreateRestorePoint,
    InstallDriverUpdates,
    ChocolateyUpgrade,
}

public sealed class ElevatedTaskRequest
{
    public ElevatedOperation Operation { get; set; }

    public List<string> Arguments { get; set; } = [];

    public bool DryRun { get; set; }
}

public sealed class ElevatedTaskResult
{
    public bool Success { get; set; }

    public int ExitCode { get; set; }

    public string? Output { get; set; }

    public bool RebootRequired { get; set; }

    /// <summary>Per-item HRESULT/exit code (e.g. Windows Update id -> HRESULT).</summary>
    public Dictionary<string, int> ItemCodes { get; set; } = [];

    public string? Error { get; set; }

    public static ElevatedTaskResult Failed(int code, string error) => new() { Success = false, ExitCode = code, Error = error };
}

/// <summary>Implemented by modules that own a privileged operation (drivers, restore points, Chocolatey).</summary>
public interface IElevatedTaskHandler
{
    ElevatedOperation Operation { get; }

    Task<ElevatedTaskResult> ExecuteAsync(ElevatedTaskRequest request, CancellationToken cancellationToken);
}

public interface IElevationService
{
    bool IsElevated { get; }

    /// <summary>Runs the task in-process when already elevated, otherwise via a UAC-elevated copy of this executable.</summary>
    Task<ElevatedTaskResult> RunAsync(ElevatedTaskRequest request, CancellationToken cancellationToken);
}

internal static class ElevationJson
{
    public static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() }, WriteIndented = false };
}

/// <summary>
/// Elevation model: the UI always runs as the standard user (asInvoker manifest). For a privileged task it writes a
/// small request file and starts "AutoUpdater.exe --elevated-task &lt;file&gt;" with the "runas" verb, which shows the
/// standard UAC prompt. The worker validates the request, runs one allow-listed handler, writes a result file and exits.
/// </summary>
public sealed class ElevationService(
    AppPaths paths,
    IEnumerable<IElevatedTaskHandler> handlers,
    ILogger<ElevationService> logger) : IElevationService
{
    public const string WorkerSwitch = "--elevated-task";
    private const int ErrorCancelled = 1223; // ERROR_CANCELLED: user declined the UAC prompt.

    public bool IsElevated { get; } = CheckElevated();

    public async Task<ElevatedTaskResult> RunAsync(ElevatedTaskRequest request, CancellationToken cancellationToken)
    {
        if (IsElevated)
        {
            return await ElevatedTaskHost.DispatchAsync(request, handlers, cancellationToken).ConfigureAwait(false);
        }

        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine executable path.");
        Directory.CreateDirectory(paths.ElevationDirectory);
        var id = Guid.NewGuid().ToString("N");
        var requestPath = Path.Combine(paths.ElevationDirectory, $"{id}.request.json");
        var resultPath = ElevatedTaskHost.ResultPathFor(requestPath);
        await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(request, ElevationJson.Options), cancellationToken).ConfigureAwait(false);

        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            psi.ArgumentList.Add(WorkerSwitch);
            psi.ArgumentList.Add(requestPath);
            logger.LogInformation("Requesting elevation for {Operation}", request.Operation);

            using var process = Process.Start(psi);
            if (process is null)
            {
                return ElevatedTaskResult.Failed(-1, "The elevated worker could not be started.");
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (!File.Exists(resultPath))
            {
                return ElevatedTaskResult.Failed(process.ExitCode, "The elevated worker exited without a result.");
            }

            var json = await File.ReadAllTextAsync(resultPath, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<ElevatedTaskResult>(json, ElevationJson.Options)
                   ?? ElevatedTaskResult.Failed(-1, "Unreadable result from elevated worker.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            logger.LogWarning("User declined the UAC prompt for {Operation}", request.Operation);
            return ElevatedTaskResult.Failed(ErrorCancelled, "Administrator permission was declined.");
        }
        finally
        {
            TryDelete(requestPath);
            TryDelete(resultPath);
        }
    }

    private static bool CheckElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Entry point logic for the elevated worker process (called from Program.Main).</summary>
public static class ElevatedTaskHost
{
    public static string ResultPathFor(string requestPath) =>
        requestPath.EndsWith(".request.json", StringComparison.OrdinalIgnoreCase)
            ? string.Concat(requestPath.AsSpan(0, requestPath.Length - ".request.json".Length), ".result.json")
            : requestPath + ".result.json";

    /// <summary>Reads the request, runs the handler, writes the result. Returns the process exit code.</summary>
    public static async Task<int> RunFromFileAsync(string requestPath, AppPaths paths, IEnumerable<IElevatedTaskHandler> handlers, CancellationToken cancellationToken)
    {
        // Only accept request files from our own hand-off folder.
        var full = Path.GetFullPath(requestPath);
        var allowedDir = Path.GetFullPath(paths.ElevationDirectory) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(allowedDir, StringComparison.OrdinalIgnoreCase) || !full.EndsWith(".request.json", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        ElevatedTaskResult result;
        try
        {
            var request = JsonSerializer.Deserialize<ElevatedTaskRequest>(await File.ReadAllTextAsync(full, cancellationToken).ConfigureAwait(false), ElevationJson.Options)
                          ?? throw new InvalidDataException("Empty request.");
            result = await DispatchAsync(request, handlers, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            result = ElevatedTaskResult.Failed(-1, ex.Message);
        }

        await File.WriteAllTextAsync(ResultPathFor(full), JsonSerializer.Serialize(result, ElevationJson.Options), cancellationToken).ConfigureAwait(false);
        return result.Success ? 0 : 1;
    }

    public static async Task<ElevatedTaskResult> DispatchAsync(ElevatedTaskRequest request, IEnumerable<IElevatedTaskHandler> handlers, CancellationToken cancellationToken)
    {
        var handler = handlers.FirstOrDefault(h => h.Operation == request.Operation);
        if (handler is null)
        {
            return ElevatedTaskResult.Failed(-1, $"No handler registered for {request.Operation}.");
        }

        try
        {
            return await handler.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            return ElevatedTaskResult.Failed(87, ex.Message); // ERROR_INVALID_PARAMETER
        }
        catch (UnauthorizedAccessException ex)
        {
            return ElevatedTaskResult.Failed(5, ex.Message); // ERROR_ACCESS_DENIED
        }
    }
}
