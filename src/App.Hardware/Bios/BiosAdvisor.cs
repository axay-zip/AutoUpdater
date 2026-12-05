using System.Globalization;
using System.Text.Json;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Orchestration;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Hardware.Bios;

/// <summary>
/// INFORMATIONAL-ONLY BIOS/UEFI advisor.
/// SAFETY RULE: this class (and the whole application) never downloads, writes or flashes firmware.
/// It compares the current firmware with optional reference metadata, explains what updates usually fix,
/// and gives step-by-step instructions the user follows on their own with the vendor's official tools.
/// </summary>
public sealed class BiosAdvisor(ISettingsStore settings, ILogger<BiosAdvisor> logger) : IBiosAdvisor
{
    private const int CheckRecommendedAfterDays = 730;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip };

    private IReadOnlyList<VendorEntry>? vendors;

    public BiosAdvisory Advise(HardwareInventory inventory, DeviceProfileInfo profile)
    {
        vendors ??= LoadVendors(Path.Combine(AppContext.BaseDirectory, "Data", "bios-vendors.json"));
        var catalog = LoadCatalog(settings.Current.BiosCatalogPath);
        return Build(inventory, profile, vendors, catalog, DateTime.Today);
    }

    /// <summary>Pure function (unit-tested).</summary>
    public static BiosAdvisory Build(
        HardwareInventory inv, DeviceProfileInfo profile, IReadOnlyList<VendorEntry> vendors, IReadOnlyList<CatalogEntry> catalog, DateTime today)
    {
        var current = inv.Bios.Version;
        var released = inv.Bios.ReleaseDate;
        int? age = released is { } r ? (int)(today - r.Date).TotalDays : null;
        var boardName = JoinNonEmpty(inv.Board.Manufacturer, inv.Board.Product);
        var systemName = JoinNonEmpty(inv.SystemManufacturer, inv.SystemModel);

        if (profile.Profile == DeviceProfile.VirtualMachine)
        {
            return new BiosAdvisory
            {
                Status = BiosAdvisoryStatus.ManagedByHost,
                CurrentVersion = current,
                CurrentReleaseDate = released,
                AgeDays = age,
                BoardOrModel = systemName,
                VendorName = profile.HypervisorName,
                Summary = $"This is a {profile.HypervisorName} virtual machine. Its firmware is virtual and is provided by the host hypervisor; it cannot and should not be flashed from inside the guest.",
                PreparationSteps =
                [
                    "Keep the hypervisor itself (Hyper-V/Windows, VMware, VirtualBox, QEMU/KVM) up to date on the HOST machine.",
                    "Install or update the guest tools / integration services inside this VM (shown on the Drivers page).",
                    "If the VM needs newer virtual firmware features (e.g. Secure Boot templates, TPM), change the VM configuration or version on the host.",
                ],
                Warnings = ["Firmware updates are managed by the host hypervisor, not inside the guest VM."],
            };
        }

        var vendor = FindVendor(vendors, inv.SystemManufacturer) ?? FindVendor(vendors, inv.Board.Manufacturer);
        var entry = catalog.FirstOrDefault(c =>
            Contains(inv.Board.Manufacturer, c.Manufacturer) && Equal(inv.Board.Product, c.Model) ||
            Contains(inv.SystemManufacturer, c.Manufacturer) && Equal(inv.SystemModel, c.Model));

        BiosAdvisoryStatus status;
        string summary;
        if (entry is not null)
        {
            var newer = VersionComparer.Compare(entry.LatestVersion, current) > 0;
            status = newer ? BiosAdvisoryStatus.UpdateListed : BiosAdvisoryStatus.UpToDate;
            summary = newer
                ? $"Reference data lists firmware {entry.LatestVersion} for {entry.Model}; you have {current}. Confirm on the vendor's support page before doing anything."
                : $"Your firmware {current} matches the newest version in the reference data for {entry.Model}. Re-check the vendor's page occasionally.";
        }
        else if (age is > CheckRecommendedAfterDays)
        {
            status = BiosAdvisoryStatus.CheckRecommended;
            summary = $"Your firmware {current} is about {age / 365} year(s) old. No reference data is available for this model, so check the vendor's support page for your exact model.";
        }
        else
        {
            status = BiosAdvisoryStatus.Unknown;
            summary = $"No reference data is available for this model. Verify on the manufacturer's support portal whether a newer version than {current ?? "your current one"} exists for your exact model and revision.";
        }

        var isAmd = inv.Cpus.Any(c => c.Manufacturer?.Contains("AMD", StringComparison.OrdinalIgnoreCase) == true || c.Name.Contains("AMD", StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<BiosHighlight> highlights = entry?.Highlights is { Count: > 0 } h ? h :
        [
            new("Security", isAmd ? "CPU microcode / AMD AGESA security fixes and firmware vulnerability patches." : "CPU microcode security fixes and firmware vulnerability patches."),
            new("Stability", "Fixes for hangs, sleep/resume, boot and USB issues."),
            new("Memory", isAmd ? "AGESA memory-training improvements and better compatibility with high-speed kits." : "Memory reference code updates and better compatibility with high-speed kits."),
            new("Compatibility", "Support for newer CPUs, GPUs, storage devices and Windows features (e.g. TPM / Secure Boot updates)."),
        ];

        var batteryDevice = profile.Profile is DeviceProfile.Laptop or DeviceProfile.Handheld;
        var model = profile.Profile == DeviceProfile.Desktop && boardName.Length > 0 ? boardName : systemName.Length > 0 ? systemName : boardName;
        var prep = new List<string>
        {
            $"Confirm your exact model and revision: Windows reports \"{model}\"{(inv.Board.Version is { Length: > 0 } rev ? $" (board version {rev})" : string.Empty)}. On desktops check the revision printed on the motherboard; on laptops/handhelds use the model number on the label.",
            vendor is null
                ? "Open your manufacturer's official support website by typing its address yourself (no search ads), and find the BIOS/UEFI downloads for that exact model."
                : $"Open the official {vendor.Name} support portal ({vendor.SupportUrl}){(vendor.Verify ? " (verify this address)" : string.Empty)} and find the BIOS/UEFI downloads for that exact model.",
            "Read the release notes of every version newer than yours; some vendors require installing an intermediate version first.",
            "Back up important files.",
            "If BitLocker or device encryption is on, suspend it first (Control Panel → BitLocker → Suspend protection) and make sure you have your recovery key.",
            "Write down custom firmware settings (XMP/EXPO memory profile, boot order, fan curves): flashing usually resets them.",
            batteryDevice
                ? "Connect the AC adapter and charge the battery above 50%. Do not unplug during the update."
                : "Make sure power is stable (a UPS is recommended). Do not flash during storms or known power issues.",
            "Download the firmware only from the official vendor page and verify the checksum if the vendor publishes one.",
        };

        var flash = new List<string>
        {
            vendor?.FlashTool is { Length: > 0 } tool
                ? $"Use the vendor's official tool: {tool}."
                : "Use the vendor's official flashing method (its Windows update utility or the flash tool built into UEFI setup).",
            "Close all applications. Start the flash and do not turn off, restart or use the device until it finishes — this can take several minutes and the screen may go black.",
            "After the automatic restart, open UEFI setup, load optimized defaults if the vendor recommends it, and re-apply your settings.",
            "Boot into Windows, resume BitLocker if you suspended it, and open AutoUpdater to confirm the new version on the System Info page.",
        };

        var warnings = new List<string>(PreUpdateGate.Evaluate(profile.Profile, new PowerState(batteryDevice, true, null, false), GatedOperation.FirmwareGuidance, minimumBatteryPercent: 50).Warnings);
        if (batteryDevice)
        {
            warnings.Insert(0, "AC power is required: AutoUpdater will not show firmware steps as ready while running on battery.");
        }

        warnings.Add("AutoUpdater never flashes firmware. These steps are for you to perform with the manufacturer's tools.");

        return new BiosAdvisory
        {
            Status = status,
            CurrentVersion = current,
            CurrentReleaseDate = released,
            AgeDays = age,
            LatestKnownVersion = entry?.LatestVersion,
            LatestKnownReleaseDate = entry?.ReleaseDate,
            VendorName = vendor?.Name ?? inv.SystemManufacturer ?? inv.Board.Manufacturer,
            BoardOrModel = model,
            SupportUrl = vendor?.SupportUrl,
            VendorFlashTool = vendor?.FlashTool,
            Summary = summary,
            Highlights = highlights,
            PreparationSteps = prep,
            FlashSteps = flash,
            Warnings = warnings,
        };
    }

    private static VendorEntry? FindVendor(IReadOnlyList<VendorEntry> vendors, string? manufacturer)
    {
        if (string.IsNullOrWhiteSpace(manufacturer))
        {
            return null;
        }

        return vendors.FirstOrDefault(v => v.Match.Any(m => m.Length <= 3
            ? string.Equals(manufacturer, m, StringComparison.OrdinalIgnoreCase) || manufacturer.StartsWith(m + " ", StringComparison.OrdinalIgnoreCase)
            : manufacturer.Contains(m, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool Contains(string? value, string? part) => value is not null && part is not null && value.Contains(part, StringComparison.OrdinalIgnoreCase);

    private static bool Equal(string? a, string? b) => a is not null && b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string JoinNonEmpty(params string?[] parts) => string.Join(' ', parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private IReadOnlyList<VendorEntry> LoadVendors(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<VendorFile>(File.ReadAllText(path), JsonOptions)?.Vendors ?? [] : [];
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Invalid bios-vendors.json");
            return [];
        }
    }

    private IReadOnlyList<CatalogEntry> LoadCatalog(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<CatalogFile>(File.ReadAllText(path), JsonOptions)?.Entries ?? [];
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Invalid BIOS reference catalog");
            return [];
        }
    }

    public sealed record VendorEntry(string[] Match, string Name, string SupportUrl, string? FlashTool, bool Verify);

    public sealed record CatalogEntry(string Manufacturer, string Model, string LatestVersion, DateTime? ReleaseDate, List<BiosHighlight>? Highlights);

    private sealed record VendorFile(List<VendorEntry> Vendors);

    private sealed record CatalogFile(List<CatalogEntry> Entries);
}
