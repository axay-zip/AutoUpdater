using System.Collections.ObjectModel;
using System.Globalization;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using AutoUpdater.Security.Feeds;
using AutoUpdater.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoUpdater.UI.ViewModels;

/// <summary>One security finding as shown in the list and the detail panel.</summary>
public sealed class SecurityFindingViewModel(SecurityFinding finding, bool canUpdate)
{
    public SecurityFinding Finding { get; } = finding;

    public string Title => Finding.Title;

    /// <summary>Screen-reader name for the list item.</summary>
    public override string ToString() => $"{Finding.Severity}: {Title}{(KnownExploited ? ", actively exploited" : string.Empty)}{(IsRunning ? ", running" : string.Empty)}";

    public string Subtitle => $"{Finding.AffectedName}{(Finding.InstalledVersion is { } v ? $" · {v}" : string.Empty)}";

    public string SeverityText => Finding.Severity.ToString().ToUpperInvariant();

    public string SeverityColor => Finding.Severity switch
    {
        FindingSeverity.Critical => "#C42B1C",
        FindingSeverity.High => "#D9620F",
        FindingSeverity.Medium => "#B88200",
        FindingSeverity.Low => "#2F8FDB",
        _ => "#6E6E78",
    };

    public bool KnownExploited => Finding.KnownExploited;

    public bool IsRunning => Finding.IsRunning;

    public bool IsPossible => Finding.Confidence == MatchConfidence.Possible;

    public string ConfidenceText => Finding.Confidence switch
    {
        MatchConfidence.Confirmed => "Confirmed: exact version checked",
        MatchConfidence.Likely => "Reported by Windows or matched by file hash",
        _ => "Possible: name match only, version not checked",
    };

    public string Summary => Finding.Summary;

    public bool CanUpdate { get; } = canUpdate;

    public List<StepItem> Steps => StepItem.From(Finding.Steps);

    public IReadOnlyList<RemediationLink> Links => Finding.Links;

    public IReadOnlyList<InfoLine> Details
    {
        get
        {
            var lines = new List<InfoLine>
            {
                new("Severity", Finding.CvssScore is { } s ? $"{Finding.Severity} (CVSS {s:0.0})" : Finding.Severity.ToString()),
                new("Match", ConfidenceText),
                new("Data source", Finding.Source),
            };
            if (Finding.InstalledVersion is { } iv)
            {
                lines.Add(new("Installed", iv));
            }

            if (Finding.FixedVersion is { } fv)
            {
                lines.Add(new("Fixed in", fv));
            }

            if (Finding.CveIds.Count > 0)
            {
                lines.Add(new("CVEs", string.Join(", ", Finding.CveIds.Take(12)) + (Finding.CveIds.Count > 12 ? $" and {Finding.CveIds.Count - 12} more" : string.Empty)));
            }

            if (Finding.KnownExploited)
            {
                lines.Add(new("Exploited", Finding.RansomwareUse ? "Yes, including in ransomware campaigns (CISA KEV)" : "Yes (CISA KEV)"));
            }

            if (Finding.IsRunning)
            {
                lines.Add(new("Running", "Yes, right now"));
            }

            return lines;
        }
    }
}

/// <summary>One PQC readiness check card.</summary>
public sealed class PqcCheckViewModel(PqcCheck check)
{
    public PqcCheck Check { get; } = check;

    public string Area => Check.Area.ToUpperInvariant();

    public string Title => Check.Title;

    public override string ToString() => $"{Title}: {StatusText}";

    public string Detail => Check.Detail;

    public string Recommendation => Check.Recommendation ?? string.Empty;

    public string EvidenceText => string.Join(Environment.NewLine, Check.Evidence);

    public string StatusText => Check.Status switch
    {
        PqcStatus.Ready => "Ready",
        PqcStatus.Partial => "Partial",
        PqcStatus.NotReady => "Not ready",
        PqcStatus.Informational => "Info",
        _ => "Not present",
    };

    public string StatusColor => Check.Status switch
    {
        PqcStatus.Ready => "#13883B",
        PqcStatus.Partial => "#B88200",
        PqcStatus.NotReady => "#C42B1C",
        _ => "#6E6E78",
    };
}

/// <summary>Security page: known vulnerabilities and post-quantum readiness.</summary>
public sealed partial class SecurityViewModel : ObservableObject
{
    private readonly AppState state;
    private readonly SecurityCoordinator security;
    private readonly UpdateCoordinator updater;

    public SecurityViewModel(AppState state, SecurityCoordinator security, UpdateCoordinator updater)
    {
        this.state = state;
        this.security = security;
        this.updater = updater;
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.Security))
            {
                Rebuild();
            }
            else if (e.PropertyName is nameof(AppState.IsSecurityScanning) or nameof(AppState.SecurityStatusText))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsScanning));
            }
        };
        Rebuild();
    }

    public ObservableCollection<SecurityFindingViewModel> Findings { get; } = [];

    public ObservableCollection<PqcCheckViewModel> PqcChecks { get; } = [];

    public IReadOnlyList<string> Filters { get; } = ["All findings", "Actively exploited", "Running now", "Apps", "Windows & settings", "Drivers & processor"];

    [ObservableProperty]
    public partial string SelectedFilter { get; set; } = "All findings";

    [ObservableProperty]
    public partial SecurityFindingViewModel? SelectedFinding { get; set; }

    /// <summary>0 = Vulnerabilities, 1 = PQC readiness.</summary>
    [ObservableProperty]
    public partial int SelectedSection { get; set; }

    public bool ShowVulnerabilities => SelectedSection == 0;

    public bool ShowPqc => SelectedSection == 1;

    public bool IsScanning => state.IsSecurityScanning;

    public bool HasReport => state.Security is not null;

    public string StatusText => state.IsSecurityScanning ? state.SecurityStatusText
        : state.Security is { } r ? $"Checked {r.CompletedAt.ToString("g", CultureInfo.CurrentCulture)} · {r.Findings.Count} finding(s) · {r.ExploitedCount} actively exploited"
        : state.SecurityStatusText is { Length: > 0 } s ? s : "Not checked yet. The check runs after each scan, or press Check now.";

    public string SourcesText
    {
        get
        {
            if (state.Security is not { } r)
            {
                return NvdClient.NoticeText;
            }

            var parts = r.Sources.Select(s =>
                $"{s.Name}: {(s.UpdatedAt is { } u ? u.ToString("g", CultureInfo.CurrentCulture) : "not used")}{(s.ItemCount > 0 ? $" ({s.ItemCount} items)" : string.Empty)}{(s.Error is { } e ? $" — {e}" : string.Empty)}");
            return string.Join(" · ", parts) + Environment.NewLine +
                   "Your app list is never uploaded: CISA KEV and LOLDrivers are downloaded and matched on this PC; NVD lookups send only product name and version. " + NvdClient.NoticeText;
        }
    }

    public int PqcScore => state.Security?.PqcScore ?? 0;

    public string PqcScoreText => state.Security is null ? "—" : $"{PqcScore}%";

    public string PqcScoreColor => state.Security is null ? "#3B4A5C" : PqcScore >= 75 ? "#13883B" : PqcScore >= 40 ? "#B88200" : "#C42B1C";

    public string PqcSummary
    {
        get
        {
            if (state.Security is not { } r)
            {
                return "Run a check to see how ready this PC is for post-quantum cryptography.";
            }

            int Count(PqcStatus s) => r.PqcChecks.Count(c => c.Status == s);
            return $"{Count(PqcStatus.Ready)} ready · {Count(PqcStatus.Partial)} partial · {Count(PqcStatus.NotReady)} not ready · {Count(PqcStatus.Informational) + Count(PqcStatus.NotApplicable)} informational. " +
                   "Post-quantum cryptography protects data against future quantum computers; readiness grows as Windows, browsers and apps adopt ML-KEM and ML-DSA.";
        }
    }

    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedSectionChanged(int value)
    {
        OnPropertyChanged(nameof(ShowVulnerabilities));
        OnPropertyChanged(nameof(ShowPqc));
    }

    [RelayCommand]
    private Task RunCheckAsync() => security.RunAsync();

    [RelayCommand]
    private async Task UpdateSelectedAsync()
    {
        if (SelectedFinding?.Finding.SoftwareKey is { } key && state.FindRow(key) is { } row)
        {
            await updater.UpdateAppsAsync([row]).ConfigureAwait(true);
        }
    }

    private void Rebuild()
    {
        PqcChecks.Clear();
        foreach (var check in state.Security?.PqcChecks ?? [])
        {
            PqcChecks.Add(new PqcCheckViewModel(check));
        }

        ApplyFilter();
        foreach (var name in new[] { nameof(StatusText), nameof(SourcesText), nameof(PqcScore), nameof(PqcScoreText), nameof(PqcScoreColor), nameof(PqcSummary), nameof(HasReport) })
        {
            OnPropertyChanged(name);
        }
    }

    private void ApplyFilter()
    {
        Findings.Clear();
        foreach (var f in (state.Security?.Findings ?? []).Where(Matches))
        {
            Findings.Add(new SecurityFindingViewModel(f, f.SoftwareKey is { } k && state.FindRow(k) is { CanUpdate: true }));
        }

        SelectedFinding = Findings.FirstOrDefault();
    }

    private bool Matches(SecurityFinding f) => SelectedFilter switch
    {
        "Actively exploited" => f.KnownExploited,
        "Running now" => f.IsRunning,
        "Apps" => f.Category == FindingCategory.Application,
        "Windows & settings" => f.Category is FindingCategory.WindowsUpdate or FindingCategory.OperatingSystem or FindingCategory.Configuration,
        "Drivers & processor" => f.Category is FindingCategory.Driver or FindingCategory.Processor,
        _ => true,
    };
}
