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
    public async Task<DriverScanResult> ScanAsync(DeviceProfile profile, CancellationToken cancellationToken)
    {
        var installedTask = Task.Run(ReadInstalledDrivers, cancellationToken);
        var problemsTask = Task.Run(ReadProblemDevices, cancellationToken);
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

        await Task.WhenAll(installedTask, problemsTask, wuTask).ConfigureAwait(false);
        var installed = installedTask.Result;
        var problems = problemsTask.Result;
        var (updates, wuMessage) = wuTask.Result;

        var drivers = Combine(installed, problems, updates, profile);
        logger.LogInformation("Drivers: {Count} devices, {Updates} updates, {Problems} problems", drivers.Count, drivers.Count(d => d.Status == DriverStatus.UpdateAvailable), drivers.Count(d => d.Status == DriverStatus.Problem));
        return new DriverScanResult(drivers, DateTimeOffset.Now, wuMessage);
    }

    /// <summary>Pure merge step (unit-tested): pairs updates with installed devices by hardware id and sets priorities.</summary>
    public static IReadOnlyList<DriverItem> Combine(
        IReadOnlyList<DriverItem> installed,
        IReadOnlyDictionary<string, int> problemCodes,
        IReadOnlyList<WuDriverUpdate> updates,
        DeviceProfile profile)
    {
        var remaining = updates.ToList();
        var result = new List<DriverItem>();

        foreach (var d in installed)
        {
            var update = remaining.FirstOrDefault(u => u.HardwareId is not null && d.HardwareId is not null &&
                                                       string.Equals(u.HardwareId, d.HardwareId, StringComparison.OrdinalIgnoreCase));
            if (update is not null)
            {
                remaining.Remove(update);
            }

            var problem = d.DeviceInstanceId is not null && problemCodes.TryGetValue(d.DeviceInstanceId, out var code) ? code : (int?)null;
            result.Add(d with
            {
                AvailableVersion = update is null ? null : VersionFromTitle(update.Title),
                AvailableDate = update?.DriverDate,
                UpdateId = update?.UpdateId,
                UpdateTitle = update?.Title,
                UpdateSource = update is null ? null : "Windows Update",
                Status = problem is not null ? DriverStatus.Problem : update is not null ? DriverStatus.UpdateAvailable : DriverStatus.UpToDate,
                ProblemCode = problem,
                Priority = DriverPrioritizer.PriorityFor(profile, d.DeviceClass, d.DeviceName),
            });
        }

        // Updates for devices we could not correlate (e.g. device currently without a driver).
        result.AddRange(remaining.Select(u => new DriverItem
        {
            DeviceName = u.DriverModel ?? u.Title,
            DeviceClass = u.DriverClass,
            HardwareId = u.HardwareId,
            DriverProvider = u.DriverManufacturer,
            AvailableVersion = VersionFromTitle(u.Title),
            AvailableDate = u.DriverDate,
            UpdateId = u.UpdateId,
            UpdateTitle = u.Title,
            UpdateSource = "Windows Update",
            Status = DriverStatus.UpdateAvailable,
            Priority = DriverPrioritizer.PriorityFor(profile, u.DriverClass, u.DriverModel),
        }));

        return result
            .OrderBy(d => d.Status switch { DriverStatus.Problem => 0, DriverStatus.UpdateAvailable => 1, _ => 2 })
            .ThenBy(d => d.Priority)
            .ThenBy(d => d.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<DriverInstallResult> InstallAsync(IReadOnlyList<DriverItem> drivers, bool dryRun, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        var targets = drivers.Where(d => d.UpdateId is not null).ToList();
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

    private static IReadOnlyDictionary<string, int> ReadProblemDevices() =>
        Wmi.TryQuery("SELECT DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
            .Select(o => (Id: Wmi.Str(o, "DeviceID"), Code: Wmi.Int(o, "ConfigManagerErrorCode") ?? 0))
            .Where(x => x.Id is not null && x.Code != 0)
            .GroupBy(x => x.Id!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Code, StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows Update driver titles usually end with the version: "Intel - System - 10.1.19.1".</summary>
    public static string? VersionFromTitle(string title)
    {
        var m = TrailingVersionRegex().Match(title);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"(\d+(\.\d+){1,3})\s*$")]
    private static partial Regex TrailingVersionRegex();
}
