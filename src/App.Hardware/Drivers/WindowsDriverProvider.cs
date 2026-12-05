using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Elevation;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Orchestration;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Hardware.Drivers;

/// <summary>
/// Driver inventory from WMI (Win32_PnPSignedDriver + Win32_PnPEntity problem codes) paired with driver updates
/// offered by Windows Update Agent. Installation runs in the elevated worker.
/// </summary>
public sealed partial class WindowsDriverProvider(
    IElevationService elevation,
    IFailureDiagnosticEngine diagnostics,
    ILogger<WindowsDriverProvider> logger) : IDriverProvider
{
    public const string SourceInstalled = "Installed driver, read from Windows (WMI Win32_PnPSignedDriver) for a connected device.";
    public const string SourceInstalledWithOffer = "Installed driver (WMI Win32_PnPSignedDriver) for a connected device, plus a newer driver offered by Windows Update.";
    public const string SourceNotConnected = "Driver still installed in Windows (WMI Win32_PnPSignedDriver), but the device is not connected right now.";
    public const string SourceOfferOnly = "Offered by Windows Update only. No connected device and no installed driver on this PC matches its hardware ID.";

    public async Task<DriverScanResult> ScanAsync(DeviceProfile profile, CancellationToken cancellationToken)
    {
        var installedTask = Task.Run(ReadInstalledDrivers, cancellationToken);
        var presentTask = Task.Run(ReadPresentDevices, cancellationToken);
        var wuTask = Task.Run(() =>
        {
            try
            {
                return (Updates: WindowsUpdateAgent.SearchDrivers(out _), Message: (string?)null);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                logger.LogWarning(ex, "Windows Update driver search failed");
                var d = diagnostics.Diagnose(new FailureContext { Kind = FailureItemKind.Driver, ItemName = "Windows Update", Source = "Windows Update", Stage = FailureStage.Check, Exception = ex, ExitCode = ex.HResult });
                return (Updates: (IReadOnlyList<WuDriverUpdate>)[], Message: d.Title);
            }
        }, cancellationToken);

        await Task.WhenAll(installedTask, presentTask, wuTask).ConfigureAwait(false);
        var (updates, wuMessage) = wuTask.Result;
        var drivers = Combine(installedTask.Result, presentTask.Result, updates, profile);
        var (lastSearch, _) = WindowsUpdateAgent.GetAutomaticUpdatesResults();

        logger.LogInformation(
            "Drivers: {Count} entries, {Updates} actionable updates, {Problems} problems, {NotConnected} not connected, {Offers} offers without a device",
            drivers.Count, drivers.Count(d => d.IsActionable), drivers.Count(d => d.Status == DriverStatus.Problem),
            drivers.Count(d => d.Presence == DevicePresence.NotConnected), drivers.Count(d => d.Status == DriverStatus.NotDetected));
        return new DriverScanResult(drivers, DateTimeOffset.Now, wuMessage) { WindowsUpdateLastSearch = lastSearch };
    }

    /// <summary>A device Windows currently sees (Win32_PnPEntity lists connected devices only).</summary>
    public sealed record PnpDevice(string InstanceId, IReadOnlyList<string> HardwareIds, int ErrorCode);

    /// <summary>
    /// Pure merge step (unit-tested). Pairs Windows Update offers with installed drivers by hardware id (the driver's
    /// primary id or any hardware id of the connected device), marks drivers whose device is not connected, and keeps
    /// offers that match nothing as <see cref="DriverStatus.NotDetected"/> so stale offers are visible but never actionable.
    /// </summary>
    public static IReadOnlyList<DriverItem> Combine(
        IReadOnlyList<DriverItem> installed,
        IReadOnlyDictionary<string, PnpDevice> presentDevices,
        IReadOnlyList<WuDriverUpdate> updates,
        DeviceProfile profile)
    {
        var remaining = updates.ToList();
        var result = new List<DriverItem>();

        foreach (var d in installed)
        {
            PnpDevice? device = null;
            var present = d.DeviceInstanceId is not null && presentDevices.TryGetValue(d.DeviceInstanceId, out device);
            var update = remaining.FirstOrDefault(u => u.HardwareId is not null &&
                (string.Equals(u.HardwareId, d.HardwareId, StringComparison.OrdinalIgnoreCase) ||
                 (device?.HardwareIds.Contains(u.HardwareId, StringComparer.OrdinalIgnoreCase) ?? false)));
            if (update is not null)
            {
                remaining.Remove(update);
            }

            var problem = device is { ErrorCode: not 0 } ? device.ErrorCode : (int?)null;
            result.Add(d with
            {
                AvailableVersion = update is null ? null : VersionFromTitle(update.Title),
                AvailableDate = update?.DriverDate,
                UpdateId = update?.UpdateId,
                UpdateTitle = update?.Title,
                UpdateSource = update is null ? null : "Windows Update",
                Status = problem is not null ? DriverStatus.Problem : update is not null ? DriverStatus.UpdateAvailable : DriverStatus.UpToDate,
                ProblemCode = problem,
                Presence = present ? DevicePresence.Present : DevicePresence.NotConnected,
                DataSource = !present ? SourceNotConnected : update is not null ? SourceInstalledWithOffer : SourceInstalled,
                Priority = DriverPrioritizer.PriorityFor(profile, d.DeviceClass, d.DeviceName),
            });
        }

        // Offers that match no installed driver: a connected device without a driver, or (usually) stale offers for absent hardware.
        foreach (var u in remaining)
        {
            var device = u.HardwareId is null ? null
                : presentDevices.Values.FirstOrDefault(p => p.HardwareIds.Contains(u.HardwareId, StringComparer.OrdinalIgnoreCase));
            result.Add(new DriverItem
            {
                DeviceName = u.DriverModel ?? u.Title,
                DeviceClass = u.DriverClass,
                DeviceInstanceId = device?.InstanceId,
                HardwareId = u.HardwareId,
                DriverProvider = u.DriverManufacturer,
                AvailableVersion = VersionFromTitle(u.Title),
                AvailableDate = u.DriverDate,
                UpdateId = u.UpdateId,
                UpdateTitle = u.Title,
                UpdateSource = "Windows Update",
                Status = device is null ? DriverStatus.NotDetected : DriverStatus.UpdateAvailable,
                Presence = device is null ? DevicePresence.NotDetected : DevicePresence.Present,
                DataSource = device is null ? SourceOfferOnly : "Offered by Windows Update for a connected device that has no driver installed yet.",
                Priority = DriverPrioritizer.PriorityFor(profile, u.DriverClass, u.DriverModel),
            });
        }

        return result
            .OrderBy(d => d.Status switch { DriverStatus.Problem => 0, DriverStatus.UpdateAvailable when d.Presence == DevicePresence.Present => 1, DriverStatus.NotDetected => 2, _ => 3 })
            .ThenBy(d => d.Presence)
            .ThenBy(d => d.Priority)
            .ThenBy(d => d.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
    public async Task<DriverInstallResult> InstallAsync(IReadOnlyList<DriverItem> drivers, bool dryRun, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        // Only offers for connected devices are ever installed.
        var targets = drivers.Where(d => d.IsActionable).ToList();
        foreach (var d in targets)
        {
            progress?.Report(new UpdateProgress(d.Key, d.DeviceName, UpdateStage.Downloading, null, "Waiting for administrator approval"));
        }

        var result = await elevation.RunAsync(
            new ElevatedTaskRequest { Operation = ElevatedOperation.InstallDriverUpdates, Arguments = targets.Select(t => t.UpdateId!).ToList(), DryRun = dryRun },
            cancellationToken).ConfigureAwait(false);

        var items = new List<UpdateResult>();
        foreach (var d in targets)
        {
            var hasCode = result.ItemCodes.TryGetValue(d.UpdateId!, out var code);
            var ok = hasCode ? code == 0 : result.Success;
            if (ok)
            {
                var outcome = dryRun ? UpdateOutcome.DryRun : result.RebootRequired ? UpdateOutcome.SucceededRebootRequired : UpdateOutcome.Succeeded;
                progress?.Report(new UpdateProgress(d.Key, d.DeviceName, UpdateStage.Completed, 100, result.RebootRequired ? "Installed – restart required" : "Installed"));
                items.Add(new UpdateResult(d.Key, d.DeviceName, outcome));
                continue;
            }

            var exit = hasCode ? code : result.ExitCode;
            var diagnosis = diagnostics.Diagnose(new FailureContext
            {
                Kind = FailureItemKind.Driver,
                ItemName = d.DeviceName,
                ItemId = d.UpdateId,
                Source = "Windows Update",
                DeviceClass = d.DeviceClass,
                Stage = FailureStage.Install,
                ExitCode = exit == InstallDriverUpdatesHandler.EulaRequiredCode ? null : exit,
                Output = exit == InstallDriverUpdatesHandler.EulaRequiredCode ? "requires user interaction (license terms)" : string.Concat(result.Output, " ", result.Error),
            });
            progress?.Report(new UpdateProgress(d.Key, d.DeviceName, UpdateStage.Failed, null, diagnosis.Title));
            items.Add(new UpdateResult(d.Key, d.DeviceName, UpdateOutcome.Failed) { ExitCode = exit, Diagnosis = diagnosis, Message = diagnosis.Title });
        }

        return new DriverInstallResult(items.All(i => i.IsSuccess), result.RebootRequired, items);
    }

    private static IReadOnlyList<DriverItem> ReadInstalledDrivers() =>
        Wmi.TryQuery("SELECT DeviceName, DeviceClass, DeviceID, HardWareID, DriverVersion, DriverDate, DriverProviderName, InfName, IsSigned FROM Win32_PnPSignedDriver")
            .Where(o => Wmi.Str(o, "DeviceName") is not null)
            .Select(o => new DriverItem
            {
                DeviceName = Wmi.Str(o, "DeviceName")!,
                DeviceClass = Wmi.Str(o, "DeviceClass"),
                DeviceInstanceId = Wmi.Str(o, "DeviceID"),
                HardwareId = Wmi.Str(o, "HardWareID"),
                CurrentVersion = Wmi.Str(o, "DriverVersion"),
                CurrentDate = Wmi.Date(o, "DriverDate"),
                DriverProvider = Wmi.Str(o, "DriverProviderName"),
                InfName = Wmi.Str(o, "InfName"),
                IsSigned = Wmi.Bool(o, "IsSigned") ?? true,
            })
            .ToList();

    /// <summary>Connected devices with all their hardware ids and Device Manager error code.</summary>
    private static IReadOnlyDictionary<string, PnpDevice> ReadPresentDevices() =>
        Wmi.TryQuery("SELECT DeviceID, HardwareID, ConfigManagerErrorCode FROM Win32_PnPEntity")
            .Select(o => new PnpDevice(
                Wmi.Str(o, "DeviceID") ?? string.Empty,
                Wmi.Get(o, "HardwareID") as string[] ?? [],
                Wmi.Int(o, "ConfigManagerErrorCode") ?? 0))
            .Where(p => p.InstanceId.Length > 0)
            .GroupBy(p => p.InstanceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows Update driver titles end with the version: "Intel - System - 10.1.19.1" or "NVIDIA Display Driver Update (32.0.16.1088)".</summary>
    public static string? VersionFromTitle(string title)
    {
        var m = TrailingVersionRegex().Match(title);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"(\d+(\.\d+){1,3})\)?\s*$")]
    private static partial Regex TrailingVersionRegex();
}
