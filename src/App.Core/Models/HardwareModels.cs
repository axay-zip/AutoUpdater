namespace AutoUpdater.Core.Models;

public sealed record OsInfo(string Caption, string Version, string BuildNumber, string Architecture, string? DisplayVersion);

public sealed record CpuInfo(string Name, string? Manufacturer, int Cores, int LogicalProcessors, int? MaxClockMhz);

public sealed record MemoryInfo(ulong TotalBytes, int? SpeedMts, int ModuleCount);

public sealed record GpuInfo(string Name, ulong? DedicatedMemoryBytes, string? DriverVersion);

public sealed record DiskInfo(string Drive, string? Label, ulong SizeBytes, ulong FreeBytes)
{
    public double FreePercent => SizeBytes == 0 ? 0 : FreeBytes * 100.0 / SizeBytes;
}

public sealed record BoardInfo(string? Manufacturer, string? Product, string? Version);

public sealed record BiosInfo(string? Vendor, string? Version, DateTime? ReleaseDate, bool? IsUefi);

/// <summary>Battery health = full-charge capacity / design capacity.</summary>
public sealed record BatteryInfo(int? ChargePercent, double? HealthPercent, int? CycleCount, uint? DesignCapacityMwh, uint? FullChargeCapacityMwh);

public sealed record SecurityInfo(bool? SecureBootEnabled, bool? VirtualizationFirmwareEnabled);

/// <summary>Complete hardware/system snapshot shown on the System Info page.</summary>
public sealed record HardwareInventory
{
    public required OsInfo Os { get; init; }

    public required IReadOnlyList<CpuInfo> Cpus { get; init; }

    public required MemoryInfo Memory { get; init; }

    public required IReadOnlyList<GpuInfo> Gpus { get; init; }

    public required IReadOnlyList<DiskInfo> Disks { get; init; }

    public required BoardInfo Board { get; init; }

    public required BiosInfo Bios { get; init; }

    public string? SystemManufacturer { get; init; }

    public string? SystemModel { get; init; }

    public BatteryInfo? Battery { get; init; }

    public required SecurityInfo Security { get; init; }

    public bool HypervisorPresent { get; init; }

    public bool PendingReboot { get; init; }

    /// <summary>Non-fatal collection errors (a WMI class unavailable, access denied...).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
