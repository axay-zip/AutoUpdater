namespace AutoUpdater.Core.Models;

/// <summary>Device form factor; drives layout and pre-update checks.</summary>
public enum DeviceProfile
{
    Desktop,
    Laptop,
    VirtualMachine,
    Handheld,
}

public enum HypervisorKind
{
    None,
    HyperV,
    VMware,
    VirtualBox,
    QemuKvm,
    Xen,
    Parallels,
    Other,
}

/// <summary>Raw facts gathered from SMBIOS/WMI used to classify the device. Pure data: easy to unit test.</summary>
public sealed record DeviceFacts
{
    public string? Manufacturer { get; init; }

    public string? Model { get; init; }

    public string? SystemFamily { get; init; }

    public string? BaseBoardManufacturer { get; init; }

    public string? BaseBoardProduct { get; init; }

    public string? BiosVersion { get; init; }

    /// <summary>SMBIOS chassis types (Win32_SystemEnclosure.ChassisTypes).</summary>
    public IReadOnlyList<int> ChassisTypes { get; init; } = [];

    public bool HasBattery { get; init; }

    /// <summary>Win32_ComputerSystem.HypervisorPresent. Also true on hosts with VBS/Hyper-V enabled, so not decisive alone.</summary>
    public bool HypervisorPresent { get; init; }

    public bool IsTouchCapable { get; init; }

    /// <summary>Primary internal display diagonal in inches, if known.</summary>
    public double? PrimaryDisplayInches { get; init; }
}

/// <summary>Detected profile plus the reasons, shown in the diagnostic override panel.</summary>
public sealed record DeviceProfileInfo(DeviceProfile Profile, HypervisorKind Hypervisor, IReadOnlyList<string> Reasons)
{
    public bool IsOverridden { get; init; }

    public DeviceProfile DetectedProfile { get; init; } = Profile;

    public string DisplayName => Profile switch
    {
        DeviceProfile.VirtualMachine => "Virtual Machine",
        _ => Profile.ToString(),
    };

    public string HypervisorName => Hypervisor switch
    {
        HypervisorKind.HyperV => "Hyper-V",
        HypervisorKind.QemuKvm => "QEMU/KVM",
        HypervisorKind.None => string.Empty,
        _ => Hypervisor.ToString(),
    };
}

/// <summary>Battery / AC state from GetSystemPowerStatus.</summary>
public sealed record PowerState(bool HasBattery, bool OnAcPower, int? BatteryPercent, bool IsCharging);
