using AutoUpdater.Core.Models;
using AutoUpdater.Hardware.Bios;
using AutoUpdater.Hardware.Drivers;
using AutoUpdater.Hardware.Profile;

namespace AutoUpdater.Tests.Hardware;

public class DeviceProfileClassifierTests
{
    [Theory]
    [InlineData("Microsoft Corporation", "Virtual Machine", HypervisorKind.HyperV)]
    [InlineData("VMware, Inc.", "VMware20,1", HypervisorKind.VMware)]
    [InlineData("innotek GmbH", "VirtualBox", HypervisorKind.VirtualBox)]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)", HypervisorKind.QemuKvm)]
    public void Detects_virtual_machines(string manufacturer, string model, HypervisorKind expected)
    {
        var info = DeviceProfileClassifier.Classify(new DeviceFacts { Manufacturer = manufacturer, Model = model, ChassisTypes = [1] });

        Assert.Equal(DeviceProfile.VirtualMachine, info.Profile);
        Assert.Equal(expected, info.Hypervisor);
    }

    [Fact]
    public void Surface_laptop_is_not_a_vm()
    {
        var info = DeviceProfileClassifier.Classify(new DeviceFacts { Manufacturer = "Microsoft Corporation", Model = "Surface Laptop", ChassisTypes = [9], HasBattery = true });
        Assert.Equal(DeviceProfile.Laptop, info.Profile);
    }

    [Fact]
    public void Hypervisor_present_alone_does_not_make_a_vm()
    {
        var info = DeviceProfileClassifier.Classify(new DeviceFacts { Manufacturer = "Example PC Co.", Model = "Tower 1", ChassisTypes = [3], HypervisorPresent = true });
        Assert.Equal(DeviceProfile.Desktop, info.Profile);
    }

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "ROG Ally RC71L_RC71L")]
    [InlineData("LENOVO", "83E1")]
    [InlineData("Valve", "Jupiter")]
    public void Detects_known_handhelds(string manufacturer, string model) =>
        Assert.Equal(DeviceProfile.Handheld, DeviceProfileClassifier.Classify(new DeviceFacts { Manufacturer = manufacturer, Model = model, ChassisTypes = [10], HasBattery = true }).Profile);

    [Fact]
    public void Codename_hints_require_matching_vendor()
    {
        var info = DeviceProfileClassifier.Classify(new DeviceFacts { Manufacturer = "Example PC Co.", Model = "Jupiter Desktop", ChassisTypes = [3] });
        Assert.Equal(DeviceProfile.Desktop, info.Profile);
    }

    [Fact]
    public void Small_touch_battery_device_is_handheld() =>
        Assert.Equal(DeviceProfile.Handheld, DeviceProfileClassifier.Classify(new DeviceFacts { HasBattery = true, IsTouchCapable = true, PrimaryDisplayInches = 7.0, ChassisTypes = [10] }).Profile);

    [Fact]
    public void Hand_held_chassis_type_is_handheld() =>
        Assert.Equal(DeviceProfile.Handheld, DeviceProfileClassifier.Classify(new DeviceFacts { ChassisTypes = [11] }).Profile);

    [Theory]
    [InlineData(new[] { 10 }, false, DeviceProfile.Laptop)]
    [InlineData(new[] { 31 }, true, DeviceProfile.Laptop)]
    [InlineData(new[] { 3 }, false, DeviceProfile.Desktop)]
    [InlineData(new[] { 2 }, true, DeviceProfile.Laptop)]
    [InlineData(new[] { 35 }, false, DeviceProfile.Desktop)]
    public void Chassis_and_battery_rules(int[] chassis, bool battery, DeviceProfile expected) =>
        Assert.Equal(expected, DeviceProfileClassifier.Classify(new DeviceFacts { ChassisTypes = chassis, HasBattery = battery }).Profile);
}

public class BiosAdvisorTests
{
    private static readonly DateTime Today = new(2026, 6, 1);

    private static readonly IReadOnlyList<BiosAdvisor.VendorEntry> Vendors =
        [new(["Example Boards"], "Example Boards", "https://support.example.com", "Example Flash", false)];

    private static HardwareInventory Inventory(string biosVersion, DateTime release) => new()
    {
        Os = new OsInfo("Windows", "10.0", "26100", "x64", "24H2"),
        Cpus = [new CpuInfo("Example CPU", "AuthenticAMD", 8, 16, 4000)],
        Memory = new MemoryInfo(16UL << 30, 3200, 2),
        Gpus = [],
        Disks = [],
        Board = new BoardInfo("Example Boards Inc.", "X1-PRO", "1.0"),
        Bios = new BiosInfo("Example BIOS", biosVersion, release, true),
        SystemManufacturer = "System manufacturer",
        SystemModel = "System Product Name",
        Security = new SecurityInfo(true, true),
    };

    private static DeviceProfileInfo Profile(DeviceProfile p, HypervisorKind h = HypervisorKind.None) => new(p, h, []);

    [Fact]
    public void Vm_firmware_is_managed_by_host()
    {
        var a = BiosAdvisor.Build(Inventory("1.0", Today), Profile(DeviceProfile.VirtualMachine, HypervisorKind.HyperV), Vendors, [], Today);

        Assert.Equal(BiosAdvisoryStatus.ManagedByHost, a.Status);
        Assert.Empty(a.FlashSteps);
        Assert.True(a.IsInformationalOnly);
    }

    [Fact]
    public void Catalog_lists_newer_version()
    {
        var catalog = new[] { new BiosAdvisor.CatalogEntry("Example Boards", "X1-PRO", "1.20", new DateTime(2026, 1, 1), null) };
        var a = BiosAdvisor.Build(Inventory("1.05", Today.AddDays(-100)), Profile(DeviceProfile.Desktop), Vendors, catalog, Today);

        Assert.Equal(BiosAdvisoryStatus.UpdateListed, a.Status);
        Assert.Equal("1.20", a.LatestKnownVersion);
        Assert.Equal("https://support.example.com", a.SupportUrl);
        Assert.Contains(a.FlashSteps, s => s.Contains("Example Flash", StringComparison.Ordinal));
        Assert.Contains(a.Warnings, w => w.Contains("UPS", StringComparison.Ordinal));
        Assert.Contains(a.Highlights, h => h.Description.Contains("AGESA", StringComparison.Ordinal));
    }

    [Fact]
    public void Old_firmware_without_reference_recommends_check()
    {
        var a = BiosAdvisor.Build(Inventory("0.9", Today.AddYears(-3)), Profile(DeviceProfile.Desktop), Vendors, [], Today);
        Assert.Equal(BiosAdvisoryStatus.CheckRecommended, a.Status);
    }

    [Fact]
    public void Laptop_requires_ac_and_bitlocker_suspend()
    {
        var a = BiosAdvisor.Build(Inventory("1.0", Today), Profile(DeviceProfile.Laptop), Vendors, [], Today);

        Assert.Equal(BiosAdvisoryStatus.Unknown, a.Status);
        Assert.Contains(a.Warnings, w => w.Contains("AC power", StringComparison.Ordinal));
        Assert.Contains(a.PreparationSteps, s => s.Contains("BitLocker", StringComparison.Ordinal));
        Assert.Contains(a.Warnings, w => w.Contains("never flashes", StringComparison.Ordinal));
    }
}

public class DriverCombineTests
{
    [Fact]
    public void Pairs_updates_by_hardware_id_and_prioritizes_by_profile()
    {
        var installed = new List<DriverItem>
        {
            new() { DeviceName = "Example Audio", DeviceClass = "MEDIA", HardwareId = "HDAUDIO\\FUNC_01&VEN_0000", DeviceInstanceId = "A1", CurrentVersion = "1.0" },
            new() { DeviceName = "Example GPU", DeviceClass = "Display", HardwareId = "PCI\\VEN_0000&DEV_0001", DeviceInstanceId = "G1", CurrentVersion = "30.0" },
            new() { DeviceName = "Broken Device", DeviceClass = "USB", DeviceInstanceId = "B1" },
        };
        var updates = new List<WuDriverUpdate>
        {
            new("00000000-0000-0000-0000-000000000001", "Example - Display - 31.0.1", "pci\\ven_0000&dev_0001", "Example GPU", "Display", "Example", new DateTime(2026, 1, 1), true),
            new("00000000-0000-0000-0000-000000000002", "Example - Net - 2.0", "PCI\\VEN_9999", "Example NIC", "Net", "Example", null, true),
        };
        var present = Present(
            new("A1", ["HDAUDIO\\FUNC_01&VEN_0000"], 0),
            new("G1", ["PCI\\VEN_0000&DEV_0001"], 0),
            new("B1", [], 28));

        var result = WindowsDriverProvider.Combine(installed, present, updates, DeviceProfile.Desktop);

        Assert.Equal(DriverStatus.Problem, result[0].Status);
        Assert.Equal(28, result[0].ProblemCode);
        var gpu = result.Single(d => d.DeviceName == "Example GPU");
        Assert.Equal(DriverStatus.UpdateAvailable, gpu.Status);
        Assert.True(gpu.IsActionable);
        Assert.Equal("31.0.1", gpu.AvailableVersion);
        Assert.Equal(WindowsDriverProvider.SourceInstalledWithOffer, gpu.DataSource);
        Assert.Equal(DriverStatus.UpToDate, result.Single(d => d.DeviceName == "Example Audio").Status);

        // The NIC offer matches no connected device and no installed driver: a stale offer.
        var nic = result.Single(d => d.DeviceName == "Example NIC");
        Assert.Equal(DriverStatus.NotDetected, nic.Status);
        Assert.Equal(DevicePresence.NotDetected, nic.Presence);
        Assert.False(nic.IsActionable);
    }

    [Fact]
    public void Offer_matching_a_secondary_hardware_id_of_a_connected_device_is_actionable()
    {
        var installed = new List<DriverItem> { new() { DeviceName = "Example GPU", DeviceClass = "Display", HardwareId = "PCI\\VEN_0000&DEV_0001&SUBSYS_1234", DeviceInstanceId = "G1" } };
        var present = Present(new WindowsDriverProvider.PnpDevice("G1", ["PCI\\VEN_0000&DEV_0001&SUBSYS_1234", "PCI\\VEN_0000&DEV_0001"], 0));
        var updates = new List<WuDriverUpdate> { new("00000000-0000-0000-0000-000000000003", "Example - Display - 2.0", "pci\\ven_0000&dev_0001", "Example GPU", "Display", "Example", null, true) };

        var gpu = Assert.Single(WindowsDriverProvider.Combine(installed, present, updates, DeviceProfile.Desktop));

        Assert.True(gpu.IsActionable);
    }

    [Fact]
    public void Installed_driver_for_disconnected_device_is_not_actionable()
    {
        var installed = new List<DriverItem> { new() { DeviceName = "Old Example Adapter", DeviceClass = "Net", HardwareId = "USB\\VID_0000&PID_0002", DeviceInstanceId = "OLD1" } };
        var updates = new List<WuDriverUpdate> { new("00000000-0000-0000-0000-000000000004", "Example - Net - 3.0", "USB\\VID_0000&PID_0002", "Old Example Adapter", "Net", "Example", null, true) };

        var item = Assert.Single(WindowsDriverProvider.Combine(installed, Present(), updates, DeviceProfile.Desktop));

        Assert.Equal(DevicePresence.NotConnected, item.Presence);
        Assert.Equal(WindowsDriverProvider.SourceNotConnected, item.DataSource);
        Assert.False(item.IsActionable);
    }

    [Fact]
    public void Scan_counts_only_actionable_updates()
    {
        var drivers = new List<DriverItem>
        {
            new() { DeviceName = "A", Status = DriverStatus.UpdateAvailable, UpdateId = "u1", Presence = DevicePresence.Present },
            new() { DeviceName = "B", Status = DriverStatus.NotDetected, UpdateId = "u2", Presence = DevicePresence.NotDetected },
            new() { DeviceName = "C", Status = DriverStatus.UpdateAvailable, UpdateId = "u3", Presence = DevicePresence.NotConnected },
        };
        var scan = new DriverScanResult(drivers, DateTimeOffset.Now, null);

        Assert.Equal(1, scan.UpdatesAvailable);
        Assert.Equal(1, scan.NotDetectedOffers);
    }

    [Theory]
    [InlineData("Example - System - 10.1.19.1", "10.1.19.1")]
    [InlineData("Example Display Driver Update (32.0.16.1088)", "32.0.16.1088")]
    [InlineData("Example driver without version", null)]
    public void Version_is_read_from_windows_update_titles(string title, string? expected) =>
        Assert.Equal(expected, WindowsDriverProvider.VersionFromTitle(title));

    private static Dictionary<string, WindowsDriverProvider.PnpDevice> Present(params WindowsDriverProvider.PnpDevice[] devices) =>
        devices.ToDictionary(d => d.InstanceId, StringComparer.OrdinalIgnoreCase);
}
