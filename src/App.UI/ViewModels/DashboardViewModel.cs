using System.Collections.ObjectModel;
using System.ComponentModel;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using AutoUpdater.UI.Helpers;
using AutoUpdater.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.ViewModels;

/// <summary>
/// Metro dashboard: summary tiles (adapted per form factor), pending updates master list, remediation drawer,
/// profile banner and hardware strip. Tile sizes are exposed as properties so the layout adapts by profile.
/// </summary>
public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly AppState state;
    private readonly ScanCoordinator scanner;
    private readonly UpdateCoordinator updater;
    private readonly AppUpdateCoordinator appUpdate;
    private readonly ISettingsStore settings;

    public DashboardViewModel(AppState state, ScanCoordinator scanner, UpdateCoordinator updater, AppUpdateCoordinator appUpdate, ISettingsStore settings)
    {
        this.state = state;
        this.scanner = scanner;
        this.updater = updater;
        this.appUpdate = appUpdate;
        this.settings = settings;
        state.PropertyChanged += OnStateChanged;
        Selection = new SelectAllTracker(PendingRows);
        Selection.PropertyChanged += (_, _) => OnPropertyChanged(nameof(UpdateAllText));
        state.RowsRebuilt += (_, _) => Rebuild();
        Rebuild();
    }

    /// <summary>"Select all" state for the pending list (apps and drivers).</summary>
    public SelectAllTracker Selection { get; }

    public AppState State => state;

    public ObservableCollection<TileViewModel> Tiles { get; } = [];

    public ObservableCollection<UpdateRowViewModel> PendingRows { get; } = [];

    public ObservableCollection<HardwareChip> HardwareChips { get; } = [];

    [ObservableProperty]
    public partial UpdateRowViewModel? SelectedRow { get; set; }

    public DeviceProfile Profile => state.CurrentProfile;

    public bool IsHandheld => Profile == DeviceProfile.Handheld;

    public bool IsVirtualMachine => Profile == DeviceProfile.VirtualMachine;

    public bool ShowHardwareStrip => Profile is DeviceProfile.Desktop or DeviceProfile.Laptop && HardwareChips.Count > 0;

    // ---- Adaptive tile metrics (Desktop/Laptop = default, Handheld = large touch targets, VM = compact) ----
    public double TileWidth => Profile switch { DeviceProfile.Handheld => 330, DeviceProfile.VirtualMachine => 220, _ => 250 };

    public double TileHeight => Profile switch { DeviceProfile.Handheld => 176, DeviceProfile.VirtualMachine => 122, _ => 150 };

    public double TileValueSize => Profile switch { DeviceProfile.Handheld => 60, DeviceProfile.VirtualMachine => 42, _ => 52 };

    public double ButtonMinHeight => IsHandheld ? 56 : 32;

    /// <summary>
    /// Scan status lives on this one line so the hardware strip can stay at the bottom of the window.
    /// While a scan is running, the four stage texts are appended here.
    /// </summary>
    public string MetaText
    {
        get
        {
            if (state.LastScan is { } t)
            {
                var text = $"Last scan {t:t} · {state.Software?.Items.Count ?? 0} apps · {state.Drivers?.Drivers.Count ?? 0} devices";
                return state.IsScanning ? $"{text} · {ScanProgressText}" : text;
            }

            return state.IsScanning ? ScanProgressText : "Not scanned yet — press Scan now";
        }
    }

    private string ScanProgressText =>
        $"Apps: {state.AppsStageText} · Drivers: {state.DriversStageText} · Hardware: {state.HardwareStageText} · Windows Update: {state.WindowsUpdateStageText}";

    public int UpdatableCount => Selection.SelectedCount;

    /// <summary>"Update all (N)" when everything is selected, otherwise "Update selected (N)".</summary>
    public string UpdateAllText => Selection.IsAllSelected == true ? $"Update all ({UpdatableCount})" : $"Update selected ({UpdatableCount})";

    public string InstallAppUpdateText => state.AppUpdateBusy ? "Downloading…" : "Download and install";

    public bool IsDryRun => settings.Current.DryRun;

    // ---- Banner (InfoBar) ----
    public bool BannerOpen => BannerMessage.Length > 0;

    public string BannerTitle => Profile switch
    {
        DeviceProfile.VirtualMachine => $"Running as a {HypervisorLabel} guest.",
        DeviceProfile.Handheld or DeviceProfile.Laptop when state.Power is { OnAcPower: false } => "Connect AC power",
        _ when state.RebootRequired => "Restart required",
        _ => string.Empty,
    };

    public string BannerMessage => Profile switch
    {
        DeviceProfile.VirtualMachine => "Firmware/BIOS is managed by the host hypervisor. Battery and handheld tiles are hidden; guest integration drivers are prioritized.",
        DeviceProfile.Handheld or DeviceProfile.Laptop when state.Power is { OnAcPower: false } p =>
            $"Driver installs and firmware steps need AC power. Battery is at {p.BatteryPercent}% (minimum {settings.Current.MinimumBatteryPercent}% + AC required).",
        _ when state.RebootRequired => "One or more updates need a restart to finish. Save your work and restart Windows.",
        _ => string.Empty,
    };

    /// <summary>Hypervisor name, or a generic label when the VM profile is forced on unknown hardware.</summary>
    private string HypervisorLabel => state.Profile?.HypervisorName is { Length: > 0 } name ? name : "virtual machine";

    public InfoBarSeverity BannerSeverity => IsVirtualMachine ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;

    [RelayCommand]
    private Task ScanAsync() => scanner.ScanAllAsync();

    [RelayCommand]
    private async Task UpdateAllAsync()
    {
        var selected = Selection.SelectedRows.Where(r => r.State is RowState.Ready or RowState.Failed or RowState.Skipped).ToList();
        await updater.UpdateAppsAsync(selected.Where(r => !r.IsDriver).ToList()).ConfigureAwait(true);

        // Selected drivers go through the driver workflow (power gate, optional restore point, UAC).
        var drivers = selected.Where(r => r.IsDriver).ToList();
        if (drivers.Count > 0)
        {
            await updater.InstallDriversAsync(drivers, settings.Current.CreateRestorePointBeforeDrivers).ConfigureAwait(true);
        }

        Refresh();
    }

    [RelayCommand]
    private Task InstallAppUpdateAsync() => appUpdate.InstallAsync();

    [RelayCommand]
    private void Cancel()
    {
        updater.Cancel();
        scanner.Cancel();
    }

    public void Rebuild()
    {
        BuildTiles();

        PendingRows.Clear();
        foreach (var row in state.AppRows.Where(r => r.IsPending || r.IsFailed).Concat(state.DriverRows.Where(r => r.IsPending))
                     .OrderByDescending(r => r.IsFailed).ThenBy(r => r.IsDriver))
        {
            PendingRows.Add(row);
        }

        SelectedRow = PendingRows.FirstOrDefault(r => r.IsFailed) ?? PendingRows.FirstOrDefault();

        HardwareChips.Clear();
        if (state.Inventory is { } inv)
        {
            HardwareChips.Add(new("OS", $"{inv.Os.Caption.Replace("Microsoft ", string.Empty, StringComparison.Ordinal)} {inv.Os.DisplayVersion} · {inv.Os.Architecture}", ""));
            if (inv.Cpus.FirstOrDefault() is { } cpu)
            {
                HardwareChips.Add(new("CPU", $"{cpu.Name} · {cpu.Cores}C/{cpu.LogicalProcessors}T", ""));
            }

            HardwareChips.Add(new("Memory", $"{Ui.Bytes(inv.Memory.TotalBytes)}{(inv.Memory.SpeedMts is { } s ? $" · {s} MT/s" : string.Empty)}", ""));
            if (inv.Gpus.FirstOrDefault() is { } gpu)
            {
                HardwareChips.Add(new("GPU", gpu.DedicatedMemoryBytes is { } v ? $"{gpu.Name} · {Ui.Bytes(v)}" : gpu.Name, ""));
            }

            if (inv.Disks.FirstOrDefault() is { } disk)
            {
                HardwareChips.Add(new("Storage", $"{disk.Drive} {Ui.Bytes(disk.SizeBytes)} · {disk.FreePercent:0}% free", ""));
            }

            HardwareChips.Add(new("Board", $"{inv.Board.Manufacturer} {inv.Board.Product} · BIOS {inv.Bios.Version}", ""));
        }

        Refresh();
    }

    private void BuildTiles()
    {
        Tiles.Clear();
        var sw = state.Software;
        var drv = state.Drivers;
        var appsByBadge = sw?.Items.Where(i => i.HasUpdate).GroupBy(i => i.SourceBadge).Select(g => $"{g.Count()} {g.Key}") ?? [];

        AddTile(new("Apps outdated", (sw?.UpdatesAvailable ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            sw is null ? null : $"of {sw.Items.Count}", sw is null ? "Run a scan" : string.Join(" · ", appsByBadge).OrIfEmpty("Everything is up to date"), "", "#0A64C8", "Apps"));

        var drvFooter = drv is null ? "Run a scan"
            : drv.WindowsUpdateMessage ?? string.Join(" · ", drv.Drivers.Where(d => d.Status == DriverStatus.UpdateAvailable).Take(3).Select(d => d.DeviceClass ?? d.DeviceName)).OrIfEmpty("No driver updates");
        AddTile(new("Drivers pending", (drv?.UpdatesAvailable ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture), null, drvFooter, "", "#D9620F", "Drivers"));

        if (IsHandheld && state.Inventory?.Battery is { } battery)
        {
            AddTile(new("Battery", (battery.ChargePercent ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture), "%",
                battery.HealthPercent is { } h ? $"Health {h:0}%{(battery.CycleCount is { } c ? $" · {c} cycles" : string.Empty)}" : "Health unavailable", "", "#3B4A5C", "SystemInfo"));
        }

        AddTile(new("System health", state.HealthScore.ToString(System.Globalization.CultureInfo.InvariantCulture), "/ 100",
            state.HealthNotes.FirstOrDefault() ?? "No issues found", "", "#13883B", "SystemInfo"));

        if (IsVirtualMachine)
        {
            var guest = drv?.Drivers.FirstOrDefault(d => d.Priority == 0);
            AddTile(new("Guest tools", HypervisorLabel, null,
                guest is null ? "Integration drivers not detected" : $"{guest.DeviceName} · {guest.CurrentVersion}", "", "#007A7A", "Drivers"));
        }
        else
        {
            var bios = state.Bios;
            var value = bios?.Status switch
            {
                BiosAdvisoryStatus.UpdateListed => "Update listed",
                BiosAdvisoryStatus.UpToDate => "Up to date",
                BiosAdvisoryStatus.CheckRecommended => "Check vendor",
                BiosAdvisoryStatus.Unknown => "Advisory",
                _ => "—",
            };
            AddTile(new("BIOS status", value, null, bios is null ? "Run a scan" : $"{bios.BoardOrModel} · {bios.CurrentVersion} · advisory only", "", "#6B3FB5", "Bios"));
        }

        // Security & PQC tiles (filled by the background security check).
        var sec = state.Security;
        var secValue = state.IsSecurityScanning && sec is null ? "Checking" : sec is null ? "—" : sec.HighOrCriticalCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var secFooter = sec is null
            ? (state.IsSecurityScanning ? "Checking public vulnerability data…" : "Not checked yet")
            : $"{sec.ExploitedCount} actively exploited · {sec.RunningCount} running · {sec.Findings.Count} total";
        var secColor = sec is null ? "#3B4A5C" : sec.ExploitedCount > 0 ? "#C42B1C" : sec.HighOrCriticalCount > 0 ? "#D9620F" : "#13883B";
        AddTile(new("Security issues", secValue, sec is null ? null : "high/critical", secFooter, "\uEA18", secColor, "Security"));
        AddTile(new("PQC readiness", sec is null ? "—" : $"{sec.PqcScore}", sec is null ? null : "%",
            sec is null ? "Post-quantum cryptography check" : $"{sec.PqcChecks.Count(c => c.Status == PqcStatus.Ready)} ready · {sec.PqcChecks.Count(c => c.Status == PqcStatus.NotReady)} not ready",
            "\uE72E", sec is null ? "#3B4A5C" : sec.PqcScore >= 75 ? "#13883B" : sec.PqcScore >= 40 ? "#B88200" : "#C42B1C", "Security"));

        if (IsHandheld)
        {
            AddTile(new("Controller", "Input", null, "Controller/HID drivers prioritized; firmware via vendor app", "", "#007A7A", "Drivers"));
        }
    }

    private void AddTile(TileViewModel tile) => Tiles.Add(tile with
    {
        Label = tile.Label.ToUpperInvariant(), // Metro: bold uppercase tile labels
        ValueSize = tile.IsTextValue ? Math.Round(TileValueSize * 0.58) : TileValueSize,
        LabelSize = IsHandheld ? 15 : 13,
        FooterSize = IsHandheld ? 15 : 12.5,
    });

    private void Refresh()
    {
        foreach (var name in new[]
                 {
                     nameof(Profile), nameof(IsHandheld), nameof(IsVirtualMachine), nameof(ShowHardwareStrip), nameof(TileWidth), nameof(TileHeight), nameof(TileValueSize),
                     nameof(ButtonMinHeight), nameof(MetaText), nameof(UpdatableCount), nameof(UpdateAllText), nameof(BannerOpen), nameof(BannerTitle), nameof(BannerMessage),
                     nameof(BannerSeverity), nameof(IsDryRun), nameof(InstallAppUpdateText),
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.Profile) or nameof(AppState.Bios) or nameof(AppState.Power) or nameof(AppState.HealthScore) or nameof(AppState.Security) or nameof(AppState.IsSecurityScanning))
        {
            BuildTiles();
        }

        Refresh();
    }
}

internal static class StringJoinExtensions
{
    public static string OrIfEmpty(this string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
