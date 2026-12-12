using AutoUpdater.Core.Models;

namespace AutoUpdater.Core.Abstractions;

/// <summary>
/// A source of installed software and (optionally) updates: WinGet, Store/Appx, Registry, Chocolatey, Scoop...
/// Implementations must never throw for "tool not installed": return false from <see cref="IsAvailableAsync"/>.
/// </summary>
public interface ISoftwareProvider
{
    /// <summary>Stable provider name, also used in <see cref="SoftwareItem.ProviderName"/>.</summary>
    string Name { get; }

    SoftwareSource Source { get; }

    /// <summary>Lower value wins when the same app is reported by several providers.</summary>
    int MergePriority { get; }

    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<SoftwareItem>> DiscoverAsync(CancellationToken cancellationToken);

    bool CanUpdate(SoftwareItem item);

    Task<ProviderOperationResult> UpdateAsync(
        SoftwareItem item,
        UpdateRequestOptions options,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// Optional discovery that can publish a useful subset before the full inventory is ready
/// (for example winget upgrades before the full package list).
/// </summary>
public interface IIncrementalDiscoverer
{
    /// <summary>Marker stored on <see cref="ProviderStatus.Message"/> while a later pass is still running.</summary>
    public const string StillReadingMessage = "Still reading the installed list";

    Task<IReadOnlyList<SoftwareItem>> DiscoverIncrementalAsync(
        IProgress<IReadOnlyList<SoftwareItem>> partial,
        CancellationToken cancellationToken);
}

/// <summary>Enumerates drivers, finds updates and installs them.</summary>
public interface IDriverProvider
{
    Task<DriverScanResult> ScanAsync(DeviceProfile profile, CancellationToken cancellationToken);

    Task<DriverInstallResult> InstallAsync(
        IReadOnlyList<DriverItem> drivers,
        bool dryRun,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken);
}

public interface IDeviceProfileDetector
{
    Task<DeviceProfileInfo> DetectAsync(CancellationToken cancellationToken);
}

public interface IHardwareInventoryService
{
    Task<HardwareInventory> CollectAsync(CancellationToken cancellationToken);
}

public interface IBiosAdvisor
{
    BiosAdvisory Advise(HardwareInventory inventory, DeviceProfileInfo profile);
}

public interface IPowerStatusService
{
    PowerState GetPowerState();
}

public interface IRestorePointService
{
    /// <summary>Requests a System Restore point (elevated). Returns false with a message when System Restore is off.</summary>
    Task<(bool Success, string Message)> CreateAsync(string description, bool dryRun, CancellationToken cancellationToken);
}

public interface IRebootStatusService
{
    bool IsRebootPending();
}

/// <summary>Reads Windows Update state: pending (not installed) updates, restart requirement, last check/install times.</summary>
public interface IWindowsUpdateStatusService
{
    Task<WindowsUpdateStatus> GetStatusAsync(CancellationToken cancellationToken);
}

/// <summary>Launches external executables without a shell. Arguments are passed as a list (no string concatenation).</summary>
public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken);

    /// <summary>Resolves an executable on PATH (also .cmd shims); returns null when not found.</summary>
    string? FindExecutable(string name);
}

public sealed record ProcessRequest(string FileName, IReadOnlyList<string> Arguments)
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);

    public string? WorkingDirectory { get; init; }

    /// <summary>Called for each stdout/stderr line as it arrives (progress parsing).</summary>
    public Action<string>? OnOutputLine { get; init; }
}

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut)
{
    public string CombinedOutput => string.IsNullOrEmpty(StandardError) ? StandardOutput : StandardOutput + Environment.NewLine + StandardError;
}
