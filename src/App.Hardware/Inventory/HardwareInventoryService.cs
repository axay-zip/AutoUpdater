using System.Runtime.InteropServices;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Models;
using AutoUpdater.Hardware.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace AutoUpdater.Hardware.Inventory;

/// <summary>
/// Collects OS, CPU, RAM, GPU, storage, motherboard, BIOS/UEFI, battery health and virtualization state.
/// Every query is independent and non-fatal: a failing class adds a warning instead of aborting the snapshot.
/// </summary>
public sealed class HardwareInventoryService(IRebootStatusService reboot, ILogger<HardwareInventoryService> logger) : IHardwareInventoryService
{
    public Task<HardwareInventory> CollectAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var warnings = new List<string>();

        var os = Wmi.TryQuery("SELECT Caption, Version, BuildNumber FROM Win32_OperatingSystem", warnings).FirstOrDefault();
        var displayVersion = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion", null) as string;
        var osInfo = new OsInfo(
            os is null ? "Windows" : Wmi.Str(os, "Caption") ?? "Windows",
            os is null ? Environment.OSVersion.Version.ToString() : Wmi.Str(os, "Version") ?? string.Empty,
            os is null ? string.Empty : Wmi.Str(os, "BuildNumber") ?? string.Empty,
            RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
            displayVersion);

        var cpus = Wmi.TryQuery("SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, VirtualizationFirmwareEnabled FROM Win32_Processor", warnings);
        var cpuInfos = cpus.Select(c => new CpuInfo(
            Wmi.Str(c, "Name") ?? "Unknown CPU",
            Wmi.Str(c, "Manufacturer"),
            Wmi.Int(c, "NumberOfCores") ?? 0,
            Wmi.Int(c, "NumberOfLogicalProcessors") ?? 0,
            Wmi.Int(c, "MaxClockSpeed"))).ToList();

        var modules = Wmi.TryQuery("SELECT Capacity, Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory", warnings);
        var memory = new MemoryInfo(
            (ulong)modules.Sum(m => (decimal)(Wmi.ULong(m, "Capacity") ?? 0)),
            modules.Select(m => Wmi.Int(m, "ConfiguredClockSpeed") is > 0 and var c ? c : Wmi.Int(m, "Speed")).Where(s => s > 0).DefaultIfEmpty(null).Max(),
            modules.Count);

        var gpus = Wmi.TryQuery("SELECT Name, AdapterRAM, DriverVersion FROM Win32_VideoController", warnings)
            .Select(g =>
            {
                var name = Wmi.Str(g, "Name") ?? "Display adapter";
                // AdapterRAM is a 32-bit value (caps at 4 GB); prefer the 64-bit size from the display class registry key.
                var vram = ReadDedicatedVideoMemory(name) ?? Wmi.ULong(g, "AdapterRAM");
                return new GpuInfo(name, vram, Wmi.Str(g, "DriverVersion"));
            }).ToList();

        var disks = Wmi.TryQuery("SELECT DeviceID, VolumeName, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType = 3", warnings)
            .Select(d => new DiskInfo(Wmi.Str(d, "DeviceID") ?? "?", Wmi.Str(d, "VolumeName"), Wmi.ULong(d, "Size") ?? 0, Wmi.ULong(d, "FreeSpace") ?? 0))
            .ToList();

        var board = Wmi.TryQuery("SELECT Manufacturer, Product, Version FROM Win32_BaseBoard", warnings).FirstOrDefault();
        var bios = Wmi.TryQuery("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS", warnings).FirstOrDefault();
        var cs = Wmi.TryQuery("SELECT Manufacturer, Model, HypervisorPresent FROM Win32_ComputerSystem", warnings).FirstOrDefault();

        var inventory = new HardwareInventory
        {
            Os = osInfo,
            Cpus = cpuInfos,
            Memory = memory,
            Gpus = gpus,
            Disks = disks,
            Board = new BoardInfo(board is null ? null : Wmi.Str(board, "Manufacturer"), board is null ? null : Wmi.Str(board, "Product"), board is null ? null : Wmi.Str(board, "Version")),
            Bios = new BiosInfo(bios is null ? null : Wmi.Str(bios, "Manufacturer"), bios is null ? null : Wmi.Str(bios, "SMBIOSBIOSVersion"), bios is null ? null : Wmi.Date(bios, "ReleaseDate"), IsUefi()),
            SystemManufacturer = cs is null ? null : Wmi.Str(cs, "Manufacturer"),
            SystemModel = cs is null ? null : Wmi.Str(cs, "Model"),
            HypervisorPresent = cs is not null && Wmi.Bool(cs, "HypervisorPresent") == true,
            Battery = ReadBattery(warnings),
            Security = new SecurityInfo(SecureBootEnabled(), cpus.Select(c => Wmi.Bool(c, "VirtualizationFirmwareEnabled")).FirstOrDefault()),
            PendingReboot = reboot.IsRebootPending(),
            Warnings = warnings,
        };

        logger.LogInformation("Hardware inventory collected with {Warnings} warning(s)", warnings.Count);
        return inventory;
    }, cancellationToken);

    private static BatteryInfo? ReadBattery(List<string> warnings)
    {
        var battery = Wmi.TryQuery("SELECT EstimatedChargeRemaining FROM Win32_Battery").FirstOrDefault();
        if (battery is null)
        {
            return null;
        }

        // root\wmi battery classes may need administrator rights on some systems; health is then reported as unknown.
        var design = Wmi.TryQuery("SELECT DesignedCapacity FROM BatteryStaticData", null, @"root\wmi").Select(b => (uint?)Wmi.ULong(b, "DesignedCapacity")).FirstOrDefault();
        var full = Wmi.TryQuery("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", null, @"root\wmi").Select(b => (uint?)Wmi.ULong(b, "FullChargedCapacity")).FirstOrDefault();
        var cycles = Wmi.TryQuery("SELECT CycleCount FROM BatteryCycleCount", null, @"root\wmi").Select(b => Wmi.Int(b, "CycleCount")).FirstOrDefault();
        double? health = design is > 0 && full is > 0 ? Math.Min(100, full.Value * 100.0 / design.Value) : null;
        if (health is null)
        {
            warnings.Add("Battery health unavailable without administrator rights or vendor support.");
        }

        return new BatteryInfo(Wmi.Int(battery, "EstimatedChargeRemaining"), health, cycles, design, full);
    }

    private static ulong? ReadDedicatedVideoMemory(string adapterName)
    {
        const string displayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(displayClass);
            if (cls is null)
            {
                return null;
            }

            foreach (var sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
            {
                using var k = cls.OpenSubKey(sub);
                if (k?.GetValue("DriverDesc") is string desc && string.Equals(desc, adapterName, StringComparison.OrdinalIgnoreCase)
                    && k.GetValue("HardwareInformation.qwMemorySize") is long size && size > 0)
                {
                    return (ulong)size;
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static bool? IsUefi() =>
        NativeMethods.GetFirmwareType(out var type) ? type == NativeMethods.FirmwareType.Uefi : null;

    private static bool? SecureBootEnabled() =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled", null) is int v ? v == 1 : null;
}
