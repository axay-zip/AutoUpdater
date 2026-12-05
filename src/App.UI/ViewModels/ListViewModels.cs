using System.Collections.ObjectModel;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Orchestration;
using AutoUpdater.Core.Settings;
using AutoUpdater.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoUpdater.UI.ViewModels;

/// <summary>Apps page: every discovered app with search, source filter, selective update, exclude and pin.</summary>
public sealed partial class AppsViewModel : ObservableObject
{
    private readonly AppState state;
    private readonly UpdateCoordinator updater;
    private readonly ScanCoordinator scanner;
    private readonly ISettingsStore settings;

    public AppsViewModel(AppState state, UpdateCoordinator updater, ScanCoordinator scanner, ISettingsStore settings)
    {
        this.state = state;
        this.updater = updater;
        this.scanner = scanner;
        this.settings = settings;
        state.RowsRebuilt += (_, _) => ApplyFilter();
        ApplyFilter();
    }

    public AppState State => state;

    public ObservableCollection<UpdateRowViewModel> Rows { get; } = [];

    public IReadOnlyList<string> SourceFilters { get; } = ["All sources", "winget", "msstore", "MSIX", "Registry", "choco", "scoop", "Portable"];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedSource { get; set; } = "All sources";

    [ObservableProperty]
    public partial bool UpdatesOnly { get; set; } = true;

    [ObservableProperty]
    public partial UpdateRowViewModel? SelectedRow { get; set; }

    public string CountText => $"{Rows.Count} shown · {state.AppRows.Count(r => r.HasUpdate)} with updates";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedSourceChanged(string value) => ApplyFilter();

    partial void OnUpdatesOnlyChanged(bool value) => ApplyFilter();

    [RelayCommand]
    private Task ScanAsync() => scanner.ScanAllAsync();

    [RelayCommand]
    private Task UpdateSelectedAsync() =>
        updater.UpdateAppsAsync(Rows.Where(r => r.IsSelected && r.CanUpdate).ToList());

    [RelayCommand]
    private Task RetryInteractiveAsync() =>
        SelectedRow is { CanUpdate: true } row ? updater.UpdateAppsAsync([row], interactive: true) : Task.CompletedTask;

    [RelayCommand]
    private void ExcludeSelected()
    {
        if (SelectedRow?.Software is { } item && !settings.Current.IsExcluded(item))
        {
            settings.Current.ExcludedIds.Add(item.Id);
            settings.Save();
            MarkRow(SelectedRow, "Excluded");
        }
    }

    [RelayCommand]
    private void PinSelected()
    {
        if (SelectedRow?.Software is { } item)
        {
            settings.Current.PinnedVersions[item.Id] = item.CurrentVersion ?? "*";
            settings.Save();
            MarkRow(SelectedRow, $"Pinned at {item.CurrentVersion}");
        }
    }

    private static void MarkRow(UpdateRowViewModel row, string text)
    {
        row.IsSelected = false;
        row.State = RowState.Skipped;
        row.StatusText = text;
    }

    private void ApplyFilter()
    {
        var q = SearchText.Trim();
        Rows.Clear();
        foreach (var r in state.AppRows.Where(r =>
                     (!UpdatesOnly || r.HasUpdate || r.IsFailed) &&
                     (SelectedSource == "All sources" || string.Equals(r.Badge, SelectedSource, StringComparison.OrdinalIgnoreCase)) &&
                     (q.Length == 0 || r.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || r.Subtitle.Contains(q, StringComparison.CurrentCultureIgnoreCase))))
        {
            Rows.Add(r);
        }

        SelectedRow ??= Rows.FirstOrDefault();
        OnPropertyChanged(nameof(CountText));
    }
}

/// <summary>Drivers page: device list, power gate, restore point option, install and restart prompt.</summary>
public sealed partial class DriversViewModel : ObservableObject
{
    private readonly AppState state;
    private readonly UpdateCoordinator updater;
    private readonly ScanCoordinator scanner;
    private readonly DriverUpdateCoordinator coordinator;
    private readonly ISettingsStore settings;

    public DriversViewModel(AppState state, UpdateCoordinator updater, ScanCoordinator scanner, DriverUpdateCoordinator coordinator, ISettingsStore settings)
    {
        this.state = state;
        this.updater = updater;
        this.scanner = scanner;
        this.coordinator = coordinator;
        this.settings = settings;
        state.RowsRebuilt += (_, _) => ApplyFilter();
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.Power) or nameof(AppState.Profile) or nameof(AppState.RebootRequired))
            {
                RefreshGate();
            }
        };
        ApplyFilter();
    }

    public AppState State => state;

    public ObservableCollection<UpdateRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    public partial bool ShowAll { get; set; }

    [ObservableProperty]
    public partial UpdateRowViewModel? SelectedRow { get; set; }

    public bool CreateRestorePoint
    {
        get => settings.Current.CreateRestorePointBeforeDrivers;
        set
        {
            settings.Current.CreateRestorePointBeforeDrivers = value;
            settings.Save();
            OnPropertyChanged();
        }
    }

    public string GateMessage => string.Join(" ", coordinator.CheckPrerequisites(state.CurrentProfile).BlockingReasons);

    public bool IsGateBlocked => GateMessage.Length > 0;

    public string PriorityHint => state.CurrentProfile switch
    {
        DeviceProfile.Laptop => "Laptop: chipset, Wi-Fi/Bluetooth, touchpad, audio, graphics and power-management drivers are listed first.",
        DeviceProfile.Desktop => "Desktop: chipset, GPU, storage/NVMe and LAN drivers are listed first.",
        DeviceProfile.VirtualMachine => "Virtual machine: guest integration / VM tools drivers are listed first.",
        DeviceProfile.Handheld => "Handheld: APU graphics, controller/input, audio and connectivity drivers are listed first.",
        _ => string.Empty,
    };

    public string WindowsUpdateMessage => state.Drivers?.WindowsUpdateMessage ?? string.Empty;

    partial void OnShowAllChanged(bool value) => ApplyFilter();

    [RelayCommand]
    private Task ScanAsync() => scanner.ScanAllAsync();

    [RelayCommand]
    private async Task InstallSelectedAsync()
    {
        state.Power = App.GetService<Core.Abstractions.IPowerStatusService>().GetPowerState();
        await updater.InstallDriversAsync(Rows.Where(r => r.IsSelected && r.CanUpdate).ToList(), CreateRestorePoint).ConfigureAwait(true);
        RefreshGate();
    }

    [RelayCommand]
    private void ExplainSelected()
    {
        if (SelectedRow is not null)
        {
            updater.ExplainManual(SelectedRow);
        }
    }

    private void RefreshGate()
    {
        OnPropertyChanged(nameof(GateMessage));
        OnPropertyChanged(nameof(IsGateBlocked));
        OnPropertyChanged(nameof(PriorityHint));
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        foreach (var r in state.DriverRows.Where(r => ShowAll || r.HasUpdate || r.IsFailed))
        {
            Rows.Add(r);
        }

        SelectedRow = Rows.FirstOrDefault(r => r.IsFailed) ?? Rows.FirstOrDefault();
        OnPropertyChanged(nameof(WindowsUpdateMessage));
        RefreshGate();
    }
}
