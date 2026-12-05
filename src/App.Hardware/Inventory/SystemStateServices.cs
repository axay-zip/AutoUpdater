using System.Management;
using System.Text.RegularExpressions;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Elevation;
using AutoUpdater.Core.Models;
using AutoUpdater.Hardware.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace AutoUpdater.Hardware.Inventory;

/// <summary>AC/battery state via GetSystemPowerStatus.</summary>
public sealed class PowerStatusService : IPowerStatusService
{
    public PowerState GetPowerState()
    {
        if (!NativeMethods.GetSystemPowerStatus(out var s))
        {
            return new PowerState(false, true, null, false);
        }

        var noBattery = s.BatteryFlag == 128 || s.BatteryFlag == 255;
        return new PowerState(
            HasBattery: !noBattery,
            OnAcPower: s.ACLineStatus == 1 || noBattery,
            BatteryPercent: s.BatteryLifePercent == 255 ? null : s.BatteryLifePercent,
            IsCharging: (s.BatteryFlag & 8) != 0);
    }
}

/// <summary>Detects a pending restart from the well-known Windows Update / CBS / file-rename markers.</summary>
public sealed class RebootStatusService : IRebootStatusService
{
    public bool IsRebootPending()
    {
        try
        {
            using var wu = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            using var cbs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            using var sm = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            return wu is not null || cbs is not null || sm?.GetValue("PendingFileRenameOperations") is string[] { Length: > 0 };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Requests a System Restore point through the elevated worker.</summary>
public sealed class RestorePointService(IElevationService elevation) : IRestorePointService
{
    public async Task<(bool Success, string Message)> CreateAsync(string description, bool dryRun, CancellationToken cancellationToken)
    {
        var result = await elevation.RunAsync(
            new ElevatedTaskRequest { Operation = ElevatedOperation.CreateRestorePoint, Arguments = [description], DryRun = dryRun },
            cancellationToken).ConfigureAwait(false);
        return (result.Success, result.Output ?? result.Error ?? string.Empty);
    }
}

/// <summary>
/// Elevated worker side: SystemRestore.CreateRestorePoint (root\default).
/// RestorePointType 10 = DEVICE_DRIVER_INSTALL, EventType 100 = BEGIN_SYSTEM_CHANGE.
/// </summary>
public sealed partial class CreateRestorePointHandler(ILogger<CreateRestorePointHandler> logger) : IElevatedTaskHandler
{
    public ElevatedOperation Operation => ElevatedOperation.CreateRestorePoint;

    public Task<ElevatedTaskResult> ExecuteAsync(ElevatedTaskRequest request, CancellationToken cancellationToken)
    {
        if (request.Arguments.Count != 1 || !DescriptionRegex().IsMatch(request.Arguments[0]))
        {
            throw new ArgumentException("Restore point description must be 1-64 plain characters.");
        }

        if (request.DryRun)
        {
            return Task.FromResult(new ElevatedTaskResult { Success = true, Output = "[dry-run] Restore point not created." });
        }

        using var cls = new ManagementClass(@"\\.\root\default", "SystemRestore", null);
        using var inParams = cls.GetMethodParameters("CreateRestorePoint");
        inParams["Description"] = request.Arguments[0];
        inParams["RestorePointType"] = 10u;
        inParams["EventType"] = 100u;
        using var outParams = cls.InvokeMethod("CreateRestorePoint", inParams, null);
        var rc = Convert.ToInt32(outParams?["ReturnValue"] ?? -1, System.Globalization.CultureInfo.InvariantCulture);
        logger.LogInformation("CreateRestorePoint returned {Code}", rc);

        return Task.FromResult(rc == 0
            ? new ElevatedTaskResult { Success = true, Output = "Restore point requested. Note: Windows creates at most one per 24 hours by default." }
            : new ElevatedTaskResult { Success = false, ExitCode = rc, Error = "System Restore is turned off or unavailable for the system drive." });
    }

    [GeneratedRegex(@"^[A-Za-z0-9 ._:()\-]{1,64}$")]
    private static partial Regex DescriptionRegex();
}
