using AutoUpdater.Core.Models;

namespace AutoUpdater.Hardware.Profile;

/// <summary>
/// Pure classification of <see cref="DeviceFacts"/> into Desktop / Laptop / VirtualMachine / Handheld.
/// Order: VM (hypervisor strings) → Handheld (known models, chassis 11, small touch screen with battery) →
/// Laptop (portable chassis types or a battery) → Desktop.
/// </summary>
public static class DeviceProfileClassifier
{
    // SMBIOS System Enclosure / Chassis Types (DMTF SMBIOS specification, Type 3).
    private static readonly int[] PortableChassis = [8, 9, 10, 14, 30, 31, 32];   // Portable, Laptop, Notebook, Sub Notebook, Tablet, Convertible, Detachable
    private const int HandHeldChassis = 11;
    private static readonly int[] DesktopChassis = [3, 4, 5, 6, 7, 13, 15, 16, 24, 35, 36];

    /// <summary>Model/manufacturer substrings of popular Windows gaming handhelds.</summary>
    private static readonly string[] HandheldModelHints =
    [
        "ROG Ally", "RC71L", "RC72L", "Legion Go", "83E1", "AYANEO", "GPD WIN", "ONEXPLAYER", "ONE-NETBOOK", "Claw", "Steam Deck", "Jupiter", "Galileo",
    ];

    public static DeviceProfileInfo Classify(DeviceFacts facts)
    {
        var reasons = new List<string>();
        var hypervisor = DetectHypervisor(facts);
        if (hypervisor != HypervisorKind.None)
        {
            reasons.Add($"SMBIOS identifies a {hypervisor} virtual machine ({facts.Manufacturer} / {facts.Model}).");
            return new DeviceProfileInfo(DeviceProfile.VirtualMachine, hypervisor, reasons);
        }

        var identity = $"{facts.Manufacturer} {facts.Model} {facts.SystemFamily} {facts.BaseBoardProduct}";
        var hint = HandheldModelHints.FirstOrDefault(h => identity.Contains(h, StringComparison.OrdinalIgnoreCase));
        // "Jupiter"/"Galileo" (Steam Deck codenames) only count for Valve hardware.
        if (hint is "Jupiter" or "Galileo" && facts.Manufacturer?.Contains("Valve", StringComparison.OrdinalIgnoreCase) != true)
        {
            hint = null;
        }

        // "Claw" only counts for MSI (Micro-Star) hardware.
        if (hint is "Claw" && facts.Manufacturer?.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase) != true)
        {
            hint = null;
        }

        if (hint is not null)
        {
            reasons.Add($"Model matches a known gaming handheld (\"{hint}\").");
            return new DeviceProfileInfo(DeviceProfile.Handheld, HypervisorKind.None, reasons);
        }

        if (facts.ChassisTypes.Contains(HandHeldChassis))
        {
            reasons.Add("SMBIOS chassis type is Hand Held (11).");
            return new DeviceProfileInfo(DeviceProfile.Handheld, HypervisorKind.None, reasons);
        }

        if (facts.HasBattery && facts.IsTouchCapable && facts.PrimaryDisplayInches is { } inches && inches <= 8.5)
        {
            reasons.Add($"Battery-powered touch device with a {inches:0.0}\" screen.");
            return new DeviceProfileInfo(DeviceProfile.Handheld, HypervisorKind.None, reasons);
        }

        if (facts.ChassisTypes.Any(PortableChassis.Contains))
        {
            reasons.Add($"SMBIOS chassis type {string.Join(",", facts.ChassisTypes)} is portable.");
            return new DeviceProfileInfo(DeviceProfile.Laptop, HypervisorKind.None, reasons);
        }

        if (facts.HasBattery && !facts.ChassisTypes.Any(DesktopChassis.Contains))
        {
            reasons.Add("A system battery is present.");
            return new DeviceProfileInfo(DeviceProfile.Laptop, HypervisorKind.None, reasons);
        }

        reasons.Add(facts.ChassisTypes.Count > 0 ? $"SMBIOS chassis type {string.Join(",", facts.ChassisTypes)} and no battery." : "No battery and no portable chassis type.");
        return new DeviceProfileInfo(DeviceProfile.Desktop, HypervisorKind.None, reasons);
    }

    public static HypervisorKind DetectHypervisor(DeviceFacts f)
    {
        var all = $"{f.Manufacturer}|{f.Model}|{f.BiosVersion}|{f.BaseBoardManufacturer}|{f.BaseBoardProduct}";
        bool Has(string s) => all.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (string.Equals(f.Model?.Trim(), "Virtual Machine", StringComparison.OrdinalIgnoreCase) && Has("Microsoft"))
        {
            return HypervisorKind.HyperV;
        }

        if (Has("VMware"))
        {
            return HypervisorKind.VMware;
        }

        if (Has("VirtualBox") || Has("innotek"))
        {
            return HypervisorKind.VirtualBox;
        }

        if (Has("QEMU") || Has("KVM") || Has("Standard PC (") || Has("Red Hat") || Has("SeaBIOS"))
        {
            return HypervisorKind.QemuKvm;
        }

        if (Has("Xen"))
        {
            return HypervisorKind.Xen;
        }

        if (Has("Parallels"))
        {
            return HypervisorKind.Parallels;
        }

        return HypervisorKind.None;
    }
}
