using System.Collections.ObjectModel;
using System.Diagnostics;
using AutoUpdater.Core.Logging;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Orchestration;
using AutoUpdater.Core.Settings;
using AutoUpdater.UI.Helpers;
using AutoUpdater.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;

namespace AutoUpdater.UI.ViewModels;

/// <summary>System Info page: Metro info cards built from the hardware inventory.</summary>
public sealed partial class SystemInfoViewModel : ObservableObject
{
    private readonly AppState state;

    public SystemInfoViewModel(AppState state)
    {
        this.state = state;
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.Inventory) or nameof(AppState.Profile))
            {
                Build();
            }

            if (e.PropertyName is nameof(AppState.WindowsUpdate) or nameof(AppState.RebootRequired))
            {
                RaiseWindowsUpdate();
            }
        };
        Build();
    }

    public ObservableCollection<InfoCardViewModel> Cards { get; } = [];

    // ---- Windows Update status tile (click opens Settings > Windows Update) ----
    private WindowsUpdateStatus? Wu => state.WindowsUpdate;

    private bool WuRestart => Wu?.RebootPending == true;

    public string WindowsUpdateTitle => Wu switch
    {
        null => state.IsBusy ? "Checking…" : "Not checked yet",
        { Error: not null } => "Status unavailable",
        { PendingCount: > 0 } w => $"{w.PendingCount} update{(w.PendingCount == 1 ? string.Empty : "s")} pending",
        _ when WuRestart => "Restart required",
        _ => "Up to date",
    };

    public string WindowsUpdateDetail
    {
        get
        {
            if (Wu is not { } w)
            {
                return "Run a scan to check Windows Update.";
            }

            if (w.Error is not null)
            {
                return w.Error;
            }

            var culture = System.Globalization.CultureInfo.CurrentCulture;
            var parts = new List<string>();
            if (w.PendingCount > 0)
            {
                parts.Add(string.Join(Environment.NewLine, w.PendingUpdates.Take(4).Select(t => "• " + t)) + (w.PendingCount > 4 ? $"{Environment.NewLine}• and {w.PendingCount - 4} more" : string.Empty));
            }

            if (WuRestart)
            {
                parts.Add("A restart is needed to finish installing updates.");
            }

            parts.Add($"Windows last checked: {w.LastSearchSuccess?.ToString("g", culture) ?? "unknown"} · last installed: {w.LastInstallSuccess?.ToString("g", culture) ?? "unknown"}");
            parts.Add("Click to open Settings › Windows Update.");
            return string.Join(Environment.NewLine, parts);
        }
    }

    /// <summary>Tile colour: orange when something is pending, green when up to date, slate when unknown.</summary>
    public string WindowsUpdateColor => Wu switch
    {
        null or { Error: not null } => "#3B4A5C",
        { PendingCount: > 0 } => "#D9620F",
        _ when WuRestart => "#D9620F",
        _ => "#13883B",
    };

    [RelayCommand]
    private async Task OpenWindowsUpdateAsync() =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:windowsupdate"));

    private void RaiseWindowsUpdate()
    {
        OnPropertyChanged(nameof(WindowsUpdateTitle));
        OnPropertyChanged(nameof(WindowsUpdateDetail));
        OnPropertyChanged(nameof(WindowsUpdateColor));
    }

    public string WarningsText => state.Inventory is { Warnings.Count: > 0 } inv ? string.Join(Environment.NewLine, inv.Warnings) : string.Empty;

    private void Build()
    {
        Cards.Clear();
        if (state.Inventory is not { } inv)
        {
            OnPropertyChanged(nameof(WarningsText));
            return;
        }

        Cards.Add(new("Operating system", "",
        [
            new("Edition", inv.Os.Caption),
            new("Version", $"{inv.Os.DisplayVersion} (build {inv.Os.BuildNumber})"),
            new("Architecture", inv.Os.Architecture),
        ]));

        foreach (var cpu in inv.Cpus)
        {
            Cards.Add(new("Processor", "",
            [
                new("Model", cpu.Name),
                new("Cores / threads", $"{cpu.Cores} / {cpu.LogicalProcessors}"),
                new("Max clock", cpu.MaxClockMhz is { } mhz ? $"{mhz} MHz" : "—"),
            ]));
        }

        Cards.Add(new("Memory", "",
        [
            new("Installed", Ui.Bytes(inv.Memory.TotalBytes)),
            new("Speed", inv.Memory.SpeedMts is { } s ? $"{s} MT/s" : "—"),
            new("Modules", inv.Memory.ModuleCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ]));

        foreach (var gpu in inv.Gpus)
        {
            Cards.Add(new("Graphics", "",
            [
                new("Adapter", gpu.Name),
                new("Dedicated memory", gpu.DedicatedMemoryBytes is { } v ? Ui.Bytes(v) : "—"),
                new("Driver", gpu.DriverVersion ?? "—"),
            ]));
        }

        Cards.Add(new("Storage", "", inv.Disks.Select(d => new InfoLine($"{d.Drive} {d.Label}".Trim(), $"{Ui.Bytes(d.FreeBytes)} free of {Ui.Bytes(d.SizeBytes)} ({d.FreePercent:0}%)")).ToList()));

        Cards.Add(new("Motherboard & firmware", "",
        [
            new("System", $"{inv.SystemManufacturer} {inv.SystemModel}".Trim()),
            new("Board", $"{inv.Board.Manufacturer} {inv.Board.Product} {inv.Board.Version}".Trim()),
            new("BIOS/UEFI", $"{inv.Bios.Vendor} {inv.Bios.Version}".Trim()),
            new("Release date", inv.Bios.ReleaseDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "—"),
            new("Firmware type", inv.Bios.IsUefi switch { true => "UEFI", false => "Legacy BIOS", _ => "—" }),
        ]));

        if (inv.Battery is { } b && state.CurrentProfile != DeviceProfile.VirtualMachine)
        {
            Cards.Add(new("Battery", "",
            [
                new("Charge", b.ChargePercent is { } c ? $"{c}%" : "—"),
                new("Health", b.HealthPercent is { } h ? $"{h:0}% of design capacity" : "Unavailable"),
                new("Cycle count", b.CycleCount?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—"),
            ]));
        }

        Cards.Add(new("Security & virtualization", "",
        [
            new("Secure Boot", inv.Security.SecureBootEnabled switch { true => "On", false => "Off", _ => "—" }),
            new("Firmware virtualization", inv.Security.VirtualizationFirmwareEnabled switch { true => "Enabled", false => "Off, or in use by Hyper-V", _ => "—" }),
            new("Hypervisor present", inv.HypervisorPresent ? "Yes" : "No"),
            new("Device profile", state.Profile?.DisplayName ?? "—"),
            new("Restart pending", inv.PendingReboot ? "Yes" : "No"),
        ]));

        OnPropertyChanged(nameof(WarningsText));
    }
}

/// <summary>BIOS Advisor page (informational only — the app never flashes firmware).</summary>
public sealed partial class BiosAdvisorViewModel : ObservableObject
{
    private readonly AppState state;

    public BiosAdvisorViewModel(AppState state)
    {
        this.state = state;
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.Bios) or nameof(AppState.Power) or nameof(AppState.Profile))
            {
                Refresh();
            }
        };
    }

    public BiosAdvisory? Advisory => state.Bios;

    public bool HasAdvisory => Advisory is not null;

    public string StatusText => Advisory?.Status switch
    {
        BiosAdvisoryStatus.UpdateListed => "Newer firmware listed",
        BiosAdvisoryStatus.UpToDate => "Matches reference data",
        BiosAdvisoryStatus.CheckRecommended => "Check the vendor portal",
        BiosAdvisoryStatus.ManagedByHost => "Managed by the host",
        BiosAdvisoryStatus.Unknown => "Verify on the vendor portal",
        _ => "Run a scan",
    };

    public string StatusColor => Advisory?.Status switch
    {
        BiosAdvisoryStatus.UpdateListed => "#6B3FB5",
        BiosAdvisoryStatus.UpToDate => "#13883B",
        BiosAdvisoryStatus.CheckRecommended => "#B88200",
        BiosAdvisoryStatus.ManagedByHost => "#007A7A",
        _ => "#3B4A5C",
    };

    public string CurrentText => Advisory is null ? string.Empty
        : $"{Advisory.CurrentVersion ?? "?"}{(Advisory.CurrentReleaseDate is { } d ? $" · {d:yyyy-MM-dd}" : string.Empty)}{(Advisory.AgeDays is { } a ? $" · {a / 30} months old" : string.Empty)}";

    public string LatestText => Advisory?.LatestKnownVersion is { } v ? $"Reference: {v}" : "No reference data for this model";

    public List<StepItem> PreparationSteps => StepItem.From(Advisory?.PreparationSteps ?? []);

    public List<StepItem> FlashSteps => StepItem.From(Advisory?.FlashSteps ?? []);

    public IReadOnlyList<BiosHighlight> Highlights => Advisory?.Highlights ?? [];

    public string WarningsText => string.Join(Environment.NewLine, Advisory?.Warnings ?? []);

    public bool HasSupportUrl => Advisory?.SupportUrl is not null;

    /// <summary>Laptop/handheld on battery: firmware steps are shown as "not ready".</summary>
    public bool PowerBlocked => state.CurrentProfile is DeviceProfile.Laptop or DeviceProfile.Handheld && state.Power is { OnAcPower: false };

    public bool StepsAvailable => Advisory is not null && Advisory.Status != BiosAdvisoryStatus.ManagedByHost;

    [RelayCommand]
    private async Task OpenSupportAsync()
    {
        if (Advisory?.SupportUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    public void Refresh()
    {
        foreach (var n in new[] { nameof(Advisory), nameof(HasAdvisory), nameof(StatusText), nameof(StatusColor), nameof(CurrentText), nameof(LatestText), nameof(PreparationSteps), nameof(FlashSteps), nameof(Highlights), nameof(WarningsText), nameof(HasSupportUrl), nameof(PowerBlocked), nameof(StepsAvailable) })
        {
            OnPropertyChanged(n);
        }
    }
}

/// <summary>Activity &amp; Logs page: live, redacted log entries.</summary>
public sealed partial class ActivityViewModel : ObservableObject
{
    private readonly AppPaths paths;
    private DispatcherQueue? dispatcher;

    public ActivityViewModel(InMemoryLogSink sink, AppPaths paths)
    {
        this.paths = paths;
        foreach (var e in sink.Snapshot().Reverse().Take(500))
        {
            Entries.Add(e);
        }

        sink.EntryAdded += (_, e) => (dispatcher ??= App.UiDispatcher)?.TryEnqueue(() =>
        {
            Entries.Insert(0, e);
            if (Entries.Count > 500)
            {
                Entries.RemoveAt(Entries.Count - 1);
            }
        });
    }

    public ObservableCollection<LogEntry> Entries { get; } = [];

    public string LogFolder => paths.UserLogDirectory;

    [RelayCommand]
    private void OpenLogFolder()
    {
        Directory.CreateDirectory(paths.UserLogDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { paths.UserLogDirectory }, UseShellExecute = false });
    }
}

/// <summary>Settings page: dry-run, profile override, providers, exclusions/pins, safety options.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsStore store;
    private readonly ScanCoordinator scanner;
    private readonly AppUpdateCoordinator appUpdate;

    public SettingsViewModel(ISettingsStore store, ScanCoordinator scanner, AppUpdateCoordinator appUpdate)
    {
        this.store = store;
        this.scanner = scanner;
        this.appUpdate = appUpdate;
        Reload();
    }

    public string ProductVersion => $"Version {Core.AppVersionInfo.Display}";

    private AppSettings S => store.Current;

    public IReadOnlyList<string> ProfileOptions { get; } = ["Auto", "Desktop", "Laptop", "VirtualMachine", "Handheld"];

    public IReadOnlyList<string> LogLevels { get; } = ["Debug", "Information", "Warning", "Error"];

    /// <summary>"System" follows the Windows light/dark setting.</summary>
    public IReadOnlyList<string> ThemeOptions { get; } = ["System", "Light", "Dark"];

    /// <summary>Saved to settings; MainWindow listens to settings changes and applies it immediately.</summary>
    public string AppTheme
    {
        get => S.Theme;
        set
        {
            // Changing the theme re-templates this ComboBox, which can push the same (or a transient null) value back.
            // Ignore those so a theme change can never feed back into another save/apply cycle.
            if (string.IsNullOrEmpty(value) || string.Equals(value, S.Theme, StringComparison.Ordinal))
            {
                return;
            }

            Set(() => S.Theme = value);
        }
    }

    public ObservableCollection<string> Exclusions { get; } = [];

    public ObservableCollection<string> Pins { get; } = [];

    public bool DryRun { get => S.DryRun; set => Set(() => S.DryRun = value); }

    public bool EnableChocolatey { get => S.EnableChocolatey; set => Set(() => S.EnableChocolatey = value); }

    public bool EnableScoop { get => S.EnableScoop; set => Set(() => S.EnableScoop = value); }

    public bool IncludeUnknownVersions { get => S.IncludeUnknownVersions; set => Set(() => S.IncludeUnknownVersions = value); }

    public bool CreateRestorePoint { get => S.CreateRestorePointBeforeDrivers; set => Set(() => S.CreateRestorePointBeforeDrivers = value); }

    public bool EnableSecurityScan { get => S.EnableSecurityScan; set => Set(() => S.EnableSecurityScan = value); }

    public bool EnableNvdLookups { get => S.EnableNvdLookups; set => Set(() => S.EnableNvdLookups = value); }

    public bool HasNvdApiKey => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Core.Settings.EnvironmentOverrides.NvdApiKey));

    public string NvdKeyText => HasNvdApiKey
        ? "An NVD API key is set (AUTOUPDATER_NVD_API_KEY): faster lookups."
        : "No NVD API key: lookups are limited to about 5 per 30 seconds. Set AUTOUPDATER_NVD_API_KEY (free key from nvd.nist.gov) to speed them up.";

    public double MaxRetries { get => S.MaxRetries; set => Set(() => S.MaxRetries = Math.Clamp((int)value, 1, 5)); }

    public double MinimumBatteryPercent { get => S.MinimumBatteryPercent; set => Set(() => S.MinimumBatteryPercent = Math.Clamp((int)value, 20, 90)); }

    public string BiosCatalogPath { get => S.BiosCatalogPath ?? string.Empty; set => Set(() => S.BiosCatalogPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim()); }

    public string PortableFolders
    {
        get => string.Join(Environment.NewLine, S.PortableFolders);
        set => Set(() => S.PortableFolders = value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList());
    }

    public string LogLevel { get => S.LogLevel; set => Set(() => S.LogLevel = value); }

    public string UpdateRepository
    {
        get => S.UpdateRepository ?? string.Empty;
        set => Set(() => S.UpdateRepository = string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    [ObservableProperty]
    public partial string AppUpdateStatus { get; set; } = "Checks GitHub Releases for a newer installer. The download is verified with SHA256SUMS.txt before it runs.";

    [RelayCommand]
    private async Task CheckForAppUpdateAsync()
    {
        AppUpdateStatus = "Checking…";
        AppUpdateStatus = await appUpdate.CheckAsync().ConfigureAwait(true);
    }

    public string ProfileOverride
    {
        get => S.ProfileOverride?.ToString() ?? "Auto";
        set
        {
            // Ignore re-pushed identical/empty values (e.g. when a theme change re-templates the ComboBox).
            if (string.IsNullOrEmpty(value) || string.Equals(value, ProfileOverride, StringComparison.Ordinal))
            {
                return;
            }

            S.ProfileOverride = Enum.TryParse<DeviceProfile>(value, out var p) ? p : null;
            store.Save();
            OnPropertyChanged();
            _ = scanner.DetectProfileAsync(force: true);
        }
    }

    [RelayCommand]
    private void RemoveExclusion(string id)
    {
        S.ExcludedIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        store.Save();
        Reload();
    }

    [RelayCommand]
    private void RemovePin(string entry)
    {
        var id = entry.Split(" @ ")[0];
        S.PinnedVersions.Remove(id);
        store.Save();
        Reload();
    }

    public void Reload()
    {
        Exclusions.Clear();
        foreach (var e in S.ExcludedIds)
        {
            Exclusions.Add(e);
        }

        Pins.Clear();
        foreach (var (id, version) in S.PinnedVersions)
        {
            Pins.Add($"{id} @ {version}");
        }
    }

    private void Set(Action apply, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        apply();
        store.Save();
        OnPropertyChanged(name);
    }
}
