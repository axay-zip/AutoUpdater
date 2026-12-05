using AutoUpdater.Core.Models;

namespace AutoUpdater.Core.Orchestration;

public enum GatedOperation
{
    AppUpdate,
    DriverInstall,
    FirmwareGuidance,
}

/// <summary>Result of the profile-specific pre-update check.</summary>
public sealed record GateResult(bool Allowed, IReadOnlyList<string> BlockingReasons, IReadOnlyList<string> Warnings);

/// <summary>
/// Form-factor-adaptive pre-update checks:
///   Laptop   : AC power + minimum battery for drivers and before firmware guidance steps.
///   Handheld : AC power confirmation required for drivers/firmware steps.
///   Desktop  : no power gate; power-stability reminder for firmware.
///   VM       : firmware is host-managed.
/// </summary>
public static class PreUpdateGate
{
    public static GateResult Evaluate(DeviceProfile profile, PowerState power, GatedOperation operation, int minimumBatteryPercent)
    {
        var blocking = new List<string>();
        var warnings = new List<string>();

        var batteryDevice = profile is DeviceProfile.Laptop or DeviceProfile.Handheld;
        if (batteryDevice && operation is GatedOperation.DriverInstall or GatedOperation.FirmwareGuidance && power.HasBattery)
        {
            if (!power.OnAcPower)
            {
                blocking.Add("Connect the AC adapter before installing drivers or following firmware steps.");
            }

            if (power.BatteryPercent is { } pct && pct < minimumBatteryPercent)
            {
                blocking.Add($"Battery is at {pct}%. Charge to at least {minimumBatteryPercent}% first.");
            }
        }

        if (profile == DeviceProfile.Desktop && operation == GatedOperation.FirmwareGuidance)
        {
            warnings.Add("Use a stable power source (a UPS is recommended). A power cut during a firmware flash can leave the board unbootable.");
        }

        if (profile == DeviceProfile.VirtualMachine && operation == GatedOperation.FirmwareGuidance)
        {
            warnings.Add("This is a virtual machine: its firmware is provided and updated by the host hypervisor, not inside the guest.");
        }

        if (operation == GatedOperation.DriverInstall)
        {
            warnings.Add("Save your work: driver installs can briefly reset the display, network or audio, and may require a restart.");
        }

        return new GateResult(blocking.Count == 0, blocking, warnings);
    }
}

/// <summary>Orders drivers by what matters most for each form factor.</summary>
public static class DriverPrioritizer
{
    // Device setup class names as reported by Win32_PnPSignedDriver.DeviceClass (upper-cased for comparison).
    private static readonly Dictionary<DeviceProfile, string[]> Priorities = new()
    {
        [DeviceProfile.Laptop] = ["SYSTEM", "NET", "BLUETOOTH", "MOUSE", "HIDCLASS", "MEDIA", "AUDIOENDPOINT", "DISPLAY", "BATTERY", "FIRMWARE"],
        [DeviceProfile.Desktop] = ["SYSTEM", "DISPLAY", "SCSIADAPTER", "HDC", "NET", "MEDIA", "USB"],
        [DeviceProfile.VirtualMachine] = ["SYSTEM", "DISPLAY", "NET", "SCSIADAPTER", "HDC", "VMBUS"],
        [DeviceProfile.Handheld] = ["DISPLAY", "SYSTEM", "HIDCLASS", "XNACOMPOSITE", "XBOXCOMPOSITE", "MEDIA", "AUDIOENDPOINT", "NET", "BLUETOOTH", "BATTERY"],
    };

    public static int PriorityFor(DeviceProfile profile, string? deviceClass, string? deviceName = null)
    {
        // Guest integration drivers always come first inside a VM.
        if (profile == DeviceProfile.VirtualMachine && deviceName is not null &&
            (deviceName.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
             deviceName.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
             deviceName.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) ||
             deviceName.Contains("VirtIO", StringComparison.OrdinalIgnoreCase)))
        {
            return 0;
        }

        if (string.IsNullOrEmpty(deviceClass))
        {
            return 100;
        }

        var index = Array.IndexOf(Priorities[profile], deviceClass.ToUpperInvariant());
        return index < 0 ? 50 : index + 1;
    }
}

/// <summary>Simple 0-100 health score for the dashboard tile. Transparent penalties, easy to test.</summary>
public static class HealthScore
{
    public static (int Score, IReadOnlyList<string> Notes) Calculate(
        HardwareInventory? inventory, int outdatedApps, int pendingDrivers, int problemDevices)
    {
        var score = 100;
        var notes = new List<string>();

        void Penalty(int points, string note)
        {
            score -= points;
            notes.Add(note);
        }

        if (inventory is not null)
        {
            var systemDisk = inventory.Disks.FirstOrDefault(d => d.Drive.StartsWith("C", StringComparison.OrdinalIgnoreCase)) ?? inventory.Disks.FirstOrDefault();
            if (systemDisk is not null && systemDisk.FreePercent < 10)
            {
                Penalty(15, $"System drive has only {systemDisk.FreePercent:0}% free");
            }

            if (inventory.PendingReboot)
            {
                Penalty(10, "A restart is pending");
            }

            if (inventory.Security.SecureBootEnabled == false)
            {
                Penalty(5, "Secure Boot is off");
            }

            if (inventory.Battery?.HealthPercent is { } health && health < 60)
            {
                Penalty(5, $"Battery health {health:0}%");
            }
        }

        if (problemDevices > 0)
        {
            Penalty(Math.Min(20, problemDevices * 10), $"{problemDevices} device(s) report a problem");
        }

        if (pendingDrivers > 0)
        {
            Penalty(Math.Min(10, pendingDrivers * 3), $"{pendingDrivers} driver update(s) pending");
        }

        if (outdatedApps > 0)
        {
            Penalty(Math.Min(15, outdatedApps), $"{outdatedApps} app update(s) pending");
        }

        return (Math.Clamp(score, 0, 100), notes);
    }
}
