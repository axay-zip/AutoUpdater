using System.ComponentModel;
using AutoUpdater.Core.Elevation;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using AutoUpdater.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.ViewModels;

/// <summary>Title bar chips, navigation pane mode and the device-profile override.</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly AppState state;
    private readonly ISettingsStore settings;
    private readonly ScanCoordinator scanner;

    public ShellViewModel(AppState state, ISettingsStore settings, ScanCoordinator scanner, IElevationService elevation)
    {
        this.state = state;
        this.settings = settings;
        this.scanner = scanner;
        IsElevated = elevation.IsElevated;
        state.PropertyChanged += OnStateChanged;
        state.RowsRebuilt += (_, _) => RaiseCounts();
    }

    public AppState State => state;

    public bool IsElevated { get; }

    public string ElevationText => IsElevated ? "Administrator" : "Standard user · elevates on demand";

    public DeviceProfile Profile => state.CurrentProfile;

    public bool IsHandheld => Profile == DeviceProfile.Handheld;

    public bool IsVirtualMachine => Profile == DeviceProfile.VirtualMachine;

    public string ProfileText => state.Profile is null ? "Detecting…"
        : $"{state.Profile.DisplayName}{(state.Profile.Hypervisor != HypervisorKind.None ? $" · {state.Profile.HypervisorName}" : string.Empty)}{(state.Profile.IsOverridden ? " · override" : " · auto-detected")}";

    public string ProfileReasons => state.Profile is null ? string.Empty : string.Join(Environment.NewLine, state.Profile.Reasons);

    public string ProfileGlyph => Profile switch
    {
        DeviceProfile.Handheld => "",
        DeviceProfile.VirtualMachine => "",
        DeviceProfile.Laptop => "",
        _ => "",
    };

    public NavigationViewPaneDisplayMode PaneMode => Profile switch
    {
        DeviceProfile.Handheld => NavigationViewPaneDisplayMode.Top,
        DeviceProfile.VirtualMachine => NavigationViewPaneDisplayMode.LeftCompact,
        _ => NavigationViewPaneDisplayMode.Left,
    };

    public bool ShowBattery => state.Power?.HasBattery == true && !IsVirtualMachine;

    public string BatteryText => state.Power is { BatteryPercent: { } pct } p
        ? $"Battery {pct}% · {(p.OnAcPower ? (p.IsCharging ? "charging" : "on AC") : "not charging")}"
        : "Battery";

    public bool DryRun
    {
        get => settings.Current.DryRun;
        set
        {
            if (settings.Current.DryRun != value)
            {
                settings.Current.DryRun = value;
                settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(DryRunText));
            }
        }
    }

    public string DryRunText => DryRun ? "Dry-run On" : "Dry-run Off";

    public int AppsCount => state.Software?.UpdatesAvailable ?? 0;

    public int DriversCount => state.Drivers?.UpdatesAvailable ?? 0;

    /// <summary>High/critical security findings (badge on the Security menu item).</summary>
    public int SecurityCount => state.Security?.HighOrCriticalCount ?? 0;

    public bool HasSecurityIssues => SecurityCount > 0;

    public bool HasAppUpdates => (state.Software?.UpdatesAvailable ?? 0) > 0;

    public bool HasDriverUpdates => (state.Drivers?.UpdatesAvailable ?? 0) > 0;

    /// <summary>Diagnostic override: "Auto", "Desktop", "Laptop", "VirtualMachine", "Handheld".</summary>
    [RelayCommand]
    private async Task SetProfileOverride(string? value)
    {
        settings.Current.ProfileOverride = Enum.TryParse<DeviceProfile>(value, out var p) ? p : null;
        settings.Save();
        await scanner.DetectProfileAsync(force: true).ConfigureAwait(true);
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.Profile))
        {
            OnPropertyChanged(nameof(Profile));
            OnPropertyChanged(nameof(IsHandheld));
            OnPropertyChanged(nameof(IsVirtualMachine));
            OnPropertyChanged(nameof(ProfileText));
            OnPropertyChanged(nameof(ProfileReasons));
            OnPropertyChanged(nameof(ProfileGlyph));
            OnPropertyChanged(nameof(PaneMode));
            OnPropertyChanged(nameof(ShowBattery));
        }
        else if (e.PropertyName is nameof(AppState.Security))
        {
            OnPropertyChanged(nameof(SecurityCount));
            OnPropertyChanged(nameof(HasSecurityIssues));
        }
        else if (e.PropertyName is nameof(AppState.Power))
        {
            OnPropertyChanged(nameof(ShowBattery));
            OnPropertyChanged(nameof(BatteryText));
        }
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(AppsCount));
        OnPropertyChanged(nameof(DriversCount));
        OnPropertyChanged(nameof(HasAppUpdates));
        OnPropertyChanged(nameof(HasDriverUpdates));
    }
}
