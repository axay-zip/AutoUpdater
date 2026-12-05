using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using AutoUpdater.Hardware.Interop;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Hardware.Profile;

/// <summary>Collects <see cref="DeviceFacts"/> from WMI and classifies them; honours the diagnostic override setting.</summary>
public sealed class DeviceProfileDetector(ISettingsStore settings, ILogger<DeviceProfileDetector> logger) : IDeviceProfileDetector
{
    public Task<DeviceProfileInfo> DetectAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var facts = CollectFacts();
        var detected = DeviceProfileClassifier.Classify(facts);
        logger.LogInformation("Detected profile {Profile} ({Reasons})", detected.Profile, string.Join("; ", detected.Reasons));

        if (settings.Current.ProfileOverride is { } forced && forced != detected.Profile)
        {
            return detected with
            {
                Profile = forced,
                IsOverridden = true,
                DetectedProfile = detected.Profile,
                Reasons = [.. detected.Reasons, $"Overridden to {forced} in Settings (diagnostic override)."],
            };
        }

        return detected;
    }, cancellationToken);

    public static DeviceFacts CollectFacts()
    {
        var cs = Wmi.TryQuery("SELECT Manufacturer, Model, SystemFamily, HypervisorPresent FROM Win32_ComputerSystem").FirstOrDefault();
        var board = Wmi.TryQuery("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
        var bios = Wmi.TryQuery("SELECT SMBIOSBIOSVersion, Manufacturer FROM Win32_BIOS").FirstOrDefault();
        var enclosure = Wmi.TryQuery("SELECT ChassisTypes FROM Win32_SystemEnclosure").FirstOrDefault();
        var hasBattery = Wmi.TryQuery("SELECT DeviceID FROM Win32_Battery").Count > 0;

        var chassis = enclosure is not null && Wmi.Get(enclosure, "ChassisTypes") is ushort[] types
            ? types.Select(t => (int)t).ToArray()
            : [];

        return new DeviceFacts
        {
            Manufacturer = cs is null ? null : Wmi.Str(cs, "Manufacturer"),
            Model = cs is null ? null : Wmi.Str(cs, "Model"),
            SystemFamily = cs is null ? null : Wmi.Str(cs, "SystemFamily"),
            HypervisorPresent = cs is not null && Wmi.Bool(cs, "HypervisorPresent") == true,
            BaseBoardManufacturer = board is null ? null : Wmi.Str(board, "Manufacturer"),
            BaseBoardProduct = board is null ? null : Wmi.Str(board, "Product"),
            BiosVersion = bios is null ? null : $"{Wmi.Str(bios, "Manufacturer")} {Wmi.Str(bios, "SMBIOSBIOSVersion")}",
            ChassisTypes = chassis,
            HasBattery = hasBattery,
            IsTouchCapable = NativeMethods.GetSystemMetrics(NativeMethods.SmMaximumTouches) > 0,
            PrimaryDisplayInches = InternalDisplayInches(),
        };
    }

    /// <summary>Smallest active monitor diagonal from EDID image size (cm) — internal panels on handhelds are small.</summary>
    private static double? InternalDisplayInches()
    {
        var sizes = Wmi.TryQuery("SELECT MaxHorizontalImageSize, MaxVerticalImageSize, Active FROM WmiMonitorBasicDisplayParams", scope: @"root\wmi")
            .Where(m => Wmi.Bool(m, "Active") != false)
            .Select(m => (H: Wmi.Int(m, "MaxHorizontalImageSize") ?? 0, V: Wmi.Int(m, "MaxVerticalImageSize") ?? 0))
            .Where(s => s.H > 0 && s.V > 0)
            .Select(s => Math.Sqrt((s.H * s.H) + (s.V * s.V)) / 2.54)
            .ToList();
        return sizes.Count == 0 ? null : sizes.Min();
    }
}
