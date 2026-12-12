using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;

namespace AutoUpdater.UI.ViewModels;

/// <summary>A numbered remediation / instruction step.</summary>
public sealed record StepItem(int Number, string Text)
{
    public string NumberText => Number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static List<StepItem> From(IEnumerable<string> steps) => steps.Select((s, i) => new StepItem(i + 1, s)).ToList();
}

/// <summary>A Metro dashboard tile.</summary>
public sealed record TileViewModel(string Label, string Value, string? Unit, string Footer, string Glyph, string Color, string TargetPage)
{
    /// <summary>Text values ("Update listed") use a smaller font than numbers.</summary>
    public bool IsTextValue => !Value.All(char.IsDigit);

    /// <summary>Font sizes are set per device profile by the dashboard (bigger on handhelds, smaller on VMs).</summary>
    public double ValueSize { get; init; } = 52;

    public double LabelSize { get; init; } = 13;

    public double FooterSize { get; init; } = 12.5;
}

/// <summary>A titled card with label/value lines (System Info page).</summary>
public sealed record InfoCardViewModel(string Title, string Glyph, IReadOnlyList<InfoLine> Lines);

public sealed record InfoLine(string Label, string Value);

/// <summary>Small hardware chip on the dashboard strip.</summary>
public sealed record HardwareChip(string Label, string Value, string Glyph);

public enum RowState
{
    Info,
    Ready,
    /// <summary>Waiting for an update that is already running to finish.</summary>
    Queued,
    Working,
    Done,
    Failed,
    Manual,
    Skipped,
}

/// <summary>
/// One app or driver row shared by Dashboard, Apps and Drivers pages. Holds live progress and the failure diagnosis
/// shown in the remediation drawer.
/// </summary>
public sealed partial class UpdateRowViewModel : ObservableObject
{
    private static readonly string[] Palette = ["#1E4FA3", "#2D8CFF", "#5B2D8F", "#7A5A14", "#B4441A", "#0E6A8A", "#2E7D32", "#8E2C48", "#455A64"];

    public UpdateRowViewModel(SoftwareItem item, SoftwareScanResult? scan = null)
    {
        Software = item;
        Key = item.Key;
        Name = item.Name;
        Subtitle = item.Publisher ?? item.Note ?? string.Empty;
        Badge = item.SourceBadge;
        CurrentVersion = item.CurrentVersion ?? "?";
        AvailableVersion = item.AvailableVersion;
        CanUpdate = item.HasUpdate && item.UpdateMethod is not UpdateMethod.Manual and not UpdateMethod.None and not UpdateMethod.MicrosoftStore;
        IsManual = item.UpdateMethod is UpdateMethod.Manual or UpdateMethod.MicrosoftStore || item.Eligibility is UpdateEligibility.ManualOnly;
        IsSelected = CanUpdate;
        (State, StatusText) = item.Eligibility switch
        {
            UpdateEligibility.UpdateAvailable when CanUpdate => (RowState.Ready, "Ready"),
            UpdateEligibility.UpdateAvailable => (RowState.Manual, "Manual update"),
            UpdateEligibility.Pinned => (RowState.Skipped, "Pinned"),
            UpdateEligibility.Excluded => (RowState.Skipped, "Excluded"),
            UpdateEligibility.PolicyBlocked => (RowState.Failed, "Blocked by policy"),
            UpdateEligibility.UpToDate => (RowState.Info, "Up to date"),
            _ => (IsManual ? RowState.Manual : RowState.Info, IsManual ? "Check manually" : "Unknown"),
        };
        IsPending = item.HasUpdate;
        Details = BuildDetails(item, scan);
    }

    public UpdateRowViewModel(DriverItem driver, DriverScanResult? scan = null)
    {
        Driver = driver;
        IsDriver = true;
        Key = driver.Key;
        Name = driver.DeviceName;
        Subtitle = $"{driver.DeviceClass ?? "Device"}{(driver.CurrentDate is { } d ? $" · {d:yyyy-MM-dd}" : string.Empty)}" + driver.Presence switch
        {
            DevicePresence.NotConnected => " · not connected",
            DevicePresence.NotDetected => " · device not found on this PC",
            _ => string.Empty,
        };
        Badge = driver.UpdateSource ?? "PnP";
        CurrentVersion = driver.CurrentVersion ?? "not installed";
        AvailableVersion = driver.AvailableVersion ?? (driver.Status == DriverStatus.UpdateAvailable ? "newer" : null);
        // Offers for devices that are not connected / not on this PC are shown but never actionable.
        CanUpdate = driver.IsActionable;
        IsSelected = CanUpdate;
        IsPending = driver.IsActionable || driver.Status == DriverStatus.Problem;
        NeedsAttention = IsPending || driver.Status == DriverStatus.NotDetected || (driver.Presence == DevicePresence.NotConnected && driver.UpdateId is not null);
        (State, StatusText) = driver.Status switch
        {
            DriverStatus.NotDetected => (RowState.Skipped, "Device not found on this PC"),
            DriverStatus.UpdateAvailable when driver.Presence == DevicePresence.NotConnected => (RowState.Skipped, "Device not connected"),
            DriverStatus.UpdateAvailable => (RowState.Ready, "Ready"),
            DriverStatus.Problem => (RowState.Failed, $"Device problem (code {driver.ProblemCode})"),
            DriverStatus.UpToDate when driver.Presence == DevicePresence.NotConnected => (RowState.Info, "Not connected"),
            DriverStatus.UpToDate => (RowState.Info, "Up to date"),
            _ => (RowState.Info, "Unknown"),
        };
        Details = BuildDetails(driver, scan);
    }

    /// <summary>"Where this information comes from" lines shown in the details drawer.</summary>
    public IReadOnlyList<InfoLine> Details { get; }

    /// <summary>Shown in the Dashboard "Pending updates &amp; problems" list.</summary>
    public bool IsPending { get; }

    /// <summary>Drivers page default filter: pending items plus offers for absent or disconnected hardware.</summary>
    public bool NeedsAttention { get; }

    private static List<InfoLine> BuildDetails(SoftwareItem item, SoftwareScanResult? scan)
    {
        var lines = new List<InfoLine>
        {
            new("Data source", item.ProviderName switch
            {
                "WinGet" => $"Windows Package Manager: winget list / winget upgrade (source \"{item.SourceDetail}\")",
                "Appx" => "MSIX / Microsoft Store packages installed for your account (Windows PackageManager API)",
                "Registry" => "Programs and Features uninstall entry in the Windows Registry (HKLM / HKCU)",
                "Chocolatey" => "Chocolatey: choco list / choco outdated",
                "Scoop" => "Scoop: scoop list / scoop status",
                "Portable" => "Portable app folder from Settings (file version resource)",
                _ => item.ProviderName,
            }),
            new("Package / entry id", item.Id),
            new("Update method", item.UpdateMethod.ToString()),
        };
        if (item.AlsoSeenIn.Count > 0)
        {
            lines.Add(new("Also reported by", string.Join(", ", item.AlsoSeenIn)));
        }

        if (!string.IsNullOrWhiteSpace(item.InstallLocation))
        {
            lines.Add(new("Install location", item.InstallLocation));
        }

        if (scan is not null)
        {
            lines.Add(new("Scanned by AutoUpdater", scan.CompletedAt.ToString("g", System.Globalization.CultureInfo.CurrentCulture)));
        }

        return lines;
    }

    private static List<InfoLine> BuildDetails(DriverItem d, DriverScanResult? scan)
    {
        var lines = new List<InfoLine>
        {
            new("Data source", d.DataSource),
            new("Device status", d.Presence switch
            {
                DevicePresence.Present => "Connected (Windows lists this device right now)",
                DevicePresence.NotConnected => "Not connected (Windows only remembers the installed driver)",
                _ => "Not found (no connected device or installed driver has this hardware ID)",
            }),
        };
        if (d.HardwareId is not null)
        {
            lines.Add(new("Hardware ID", d.HardwareId));
        }

        if (d.DeviceInstanceId is not null)
        {
            lines.Add(new("Device instance", d.DeviceInstanceId));
        }

        if (d.CurrentVersion is not null)
        {
            lines.Add(new("Installed driver", $"{d.CurrentVersion}{(d.CurrentDate is { } cd ? $" ({cd:yyyy-MM-dd})" : string.Empty)}{(d.DriverProvider is { } p ? $" · {p}" : string.Empty)}{(d.InfName is { } inf ? $" · {inf}" : string.Empty)}"));
        }

        if (d.UpdateTitle is not null)
        {
            lines.Add(new("Windows Update offer", $"{d.UpdateTitle}{(d.AvailableDate is { } ad ? $" (driver date {ad:yyyy-MM-dd})" : string.Empty)}"));
        }

        if (scan is not null)
        {
            lines.Add(new("Windows last checked for updates", scan.WindowsUpdateLastSearch?.ToString("g", System.Globalization.CultureInfo.CurrentCulture) ?? "Unknown"));
            lines.Add(new("Scanned by AutoUpdater", scan.CompletedAt.ToString("g", System.Globalization.CultureInfo.CurrentCulture)));
        }

        return lines;
    }

    public SoftwareItem? Software { get; }

    public DriverItem? Driver { get; }

    public bool IsDriver { get; }

    public string Key { get; }

    public string Name { get; }

    public string Subtitle { get; }

    public string Badge { get; }

    public string CurrentVersion { get; }

    public string? AvailableVersion { get; }

    public bool CanUpdate { get; }

    public bool IsManual { get; }

    public bool HasUpdate => AvailableVersion is not null;

    public string VersionText => AvailableVersion is null ? CurrentVersion : $"{CurrentVersion} → {AvailableVersion}";

    public string Initials => new(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])).ToArray());

    /// <summary>Registry DisplayIcon (or similar) used to load a real icon. Null for drivers and sources without one.</summary>
    public string? IconPath => Software?.IconPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInitials))]
    public partial ImageSource? Icon { get; set; }

    public bool ShowInitials => Icon is null;

    public string IconColor => Palette[Math.Abs(StableHash(Name)) % Palette.Length];

    public string BadgeBackground => Badge.ToLowerInvariant() switch
    {
        "winget" => "#1D3E66",
        "msstore" or "msix" => "#3E2A66",
        "registry" => "#4A3B1A",
        "choco" => "#1F4A3A",
        "scoop" => "#3A2F4F",
        "windows update" => "#123F4A",
        _ => "#3A3A42",
    };

    public string BadgeForeground => Badge.ToLowerInvariant() switch
    {
        "winget" => "#8CC8FF",
        "msstore" or "msix" => "#C9AAFF",
        "registry" => "#FFD27A",
        "choco" => "#86E3B8",
        "scoop" => "#D6B8FF",
        "windows update" => "#7FE0F0",
        _ => "#C8C8D0",
    };

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusColor), nameof(StatusGlyph), nameof(ShowProgress), nameof(IsFailed), nameof(IsInFlight), nameof(ActionText), nameof(ActionGlyph))]
    public partial RowState State { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIndeterminate))]
    public partial double? Percent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiagnosis), nameof(Steps), nameof(Links))]
    public partial FailureDiagnosis? Diagnosis { get; set; }

    public bool HasDiagnosis => Diagnosis is not null;

    public bool IsFailed => State == RowState.Failed;

    public bool ShowProgress => State == RowState.Working;

    /// <summary>Queued or in progress: another click must not start it twice.</summary>
    public bool IsInFlight => State is RowState.Queued or RowState.Working;

    /// <summary>Label of the drawer's main action: "Retry" only after a failure.</summary>
    public string ActionText => (IsFailed, IsDriver) switch
    {
        (true, true) => "Retry install",
        (true, false) => "Retry update",
        (false, true) => "Install driver",
        _ => "Update now",
    };

    public string ActionGlyph => IsFailed ? "\uE72C" : "\uE896";

    public bool IsIndeterminate => Percent is null;

    public double PercentValue => Percent ?? 0;

    public List<StepItem> Steps => Diagnosis is null ? [] : StepItem.From(Diagnosis.Steps);

    public IReadOnlyList<RemediationLink> Links => Diagnosis?.Links ?? [];

    public string StatusColor => State switch
    {
        // Mid-tone colours that stay readable on both the light and the dark theme.
        RowState.Failed => "#D9475A",
        RowState.Done => "#3FA84F",
        RowState.Working or RowState.Queued => "#2F8FDB",
        RowState.Manual => "#C8860A",
        _ => "#8A8A94",
    };

    public string StatusGlyph => State switch
    {
        RowState.Failed => "",
        RowState.Done => "",
        RowState.Working => "",
        RowState.Queued => "\uE823",
        RowState.Manual => "",
        RowState.Skipped => "",
        _ => string.Empty,
    };

    partial void OnPercentChanged(double? value) => OnPropertyChanged(nameof(PercentValue));

    /// <summary>List items are announced by screen readers using ToString(); without this they read the type name.</summary>
    public override string ToString() => $"{Name}, {VersionText}, {StatusText}";

    private static int StableHash(string s)
    {
        unchecked
        {
            var h = 17;
            foreach (var c in s)
            {
                h = (h * 31) + c;
            }

            return h == int.MinValue ? 0 : h;
        }
    }
}
