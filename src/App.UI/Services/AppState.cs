using System.Collections.ObjectModel;
using AutoUpdater.Core.Models;
using AutoUpdater.UI.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoUpdater.UI.Services;

/// <summary>Single source of truth for the latest scan results, shared by all pages.</summary>
public sealed partial class AppState : ObservableObject
{
    [ObservableProperty]
    public partial DeviceProfileInfo? Profile { get; set; }

    [ObservableProperty]
    public partial HardwareInventory? Inventory { get; set; }

    [ObservableProperty]
    public partial SoftwareScanResult? Software { get; set; }

    [ObservableProperty]
    public partial DriverScanResult? Drivers { get; set; }

    [ObservableProperty]
    public partial BiosAdvisory? Bios { get; set; }

    [ObservableProperty]
    public partial PowerState? Power { get; set; }

    [ObservableProperty]
    public partial WindowsUpdateStatus? WindowsUpdate { get; set; }

    [ObservableProperty]
    public partial SecurityReport? Security { get; set; }

    [ObservableProperty]
    public partial bool IsSecurityScanning { get; set; }

    [ObservableProperty]
    public partial string SecurityStatusText { get; set; } = string.Empty;

    /// <summary>A scan is running (blocks scanning again and updating, because rows are being rebuilt).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsScanning { get; set; }

    /// <summary>An update is running or queued. More updates can still be queued meanwhile.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsUpdating { get; set; }

    public bool IsBusy => IsScanning || IsUpdating;

    [ObservableProperty]
    public partial string BusyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AppsStageText { get; set; } = "Not checked yet";

    [ObservableProperty]
    public partial string DriversStageText { get; set; } = "Not checked yet";

    [ObservableProperty]
    public partial string HardwareStageText { get; set; } = "Not checked yet";

    [ObservableProperty]
    public partial string WindowsUpdateStageText { get; set; } = "Not checked yet";

    /// <summary>True when GitHub has a newer installer for this version and architecture.</summary>
    [ObservableProperty]
    public partial bool AppUpdateAvailable { get; set; }

    [ObservableProperty]
    public partial string AppUpdateTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AppUpdateMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool AppUpdateBusy { get; set; }

    [ObservableProperty]
    public partial DateTimeOffset? LastScan { get; set; }

    [ObservableProperty]
    public partial bool RebootRequired { get; set; }

    [ObservableProperty]
    public partial int HealthScore { get; set; } = 100;

    [ObservableProperty]
    public partial IReadOnlyList<string> HealthNotes { get; set; } = [];

    public ObservableCollection<UpdateRowViewModel> AppRows { get; } = [];

    public ObservableCollection<UpdateRowViewModel> DriverRows { get; } = [];

    public DeviceProfile CurrentProfile => Profile?.Profile ?? DeviceProfile.Desktop;

    /// <summary>Raised after a scan replaced the row collections.</summary>
    public event EventHandler? RowsRebuilt;

    public void RaiseRowsRebuilt() => RowsRebuilt?.Invoke(this, EventArgs.Empty);

    public UpdateRowViewModel? FindRow(string key) =>
        AppRows.FirstOrDefault(r => r.Key == key) ?? DriverRows.FirstOrDefault(r => r.Key == key);
}
