using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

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

    public UpdateRowViewModel(SoftwareItem item)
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
    }

    public UpdateRowViewModel(DriverItem driver)
    {
        Driver = driver;
        IsDriver = true;
        Key = driver.Key;
        Name = driver.DeviceName;
        Subtitle = $"{driver.DeviceClass ?? "Device"}{(driver.CurrentDate is { } d ? $" · {d:yyyy-MM-dd}" : string.Empty)}";
        Badge = driver.UpdateSource ?? "PnP";
        CurrentVersion = driver.CurrentVersion ?? "?";
        AvailableVersion = driver.AvailableVersion ?? (driver.Status == DriverStatus.UpdateAvailable ? "newer" : null);
        CanUpdate = driver.Status == DriverStatus.UpdateAvailable && driver.UpdateId is not null;
        IsSelected = CanUpdate;
        (State, StatusText) = driver.Status switch
        {
            DriverStatus.UpdateAvailable => (RowState.Ready, "Ready"),
            DriverStatus.Problem => (RowState.Failed, $"Device problem (code {driver.ProblemCode})"),
            DriverStatus.UpToDate => (RowState.Info, "Up to date"),
            _ => (RowState.Info, "Unknown"),
        };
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
    [NotifyPropertyChangedFor(nameof(StatusColor), nameof(StatusGlyph), nameof(ShowProgress), nameof(IsFailed))]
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

    public bool IsIndeterminate => Percent is null;

    public double PercentValue => Percent ?? 0;

    public List<StepItem> Steps => Diagnosis is null ? [] : StepItem.From(Diagnosis.Steps);

    public IReadOnlyList<RemediationLink> Links => Diagnosis?.Links ?? [];

    public string StatusColor => State switch
    {
        RowState.Failed => "#FF99A4",
        RowState.Done => "#6CCB5F",
        RowState.Working => "#4CC2FF",
        RowState.Manual => "#FCE100",
        _ => "#A9A9B3",
    };

    public string StatusGlyph => State switch
    {
        RowState.Failed => "",
        RowState.Done => "",
        RowState.Working => "",
        RowState.Manual => "",
        RowState.Skipped => "",
        _ => string.Empty,
    };

    partial void OnPercentChanged(double? value) => OnPropertyChanged(nameof(PercentValue));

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
