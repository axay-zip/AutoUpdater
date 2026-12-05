using AutoUpdater.Core.Diagnostics;

namespace AutoUpdater.Core.Models;

public enum FindingSeverity
{
    Info,
    Low,
    Medium,
    High,
    Critical,
}

public enum FindingCategory
{
    Application,
    WindowsUpdate,
    OperatingSystem,
    Driver,
    Processor,
    Configuration,
}

/// <summary>How sure the match between public vulnerability data and this PC is.</summary>
public enum MatchConfidence
{
    /// <summary>Exact product id and version checked against the published affected version ranges.</summary>
    Confirmed,
    /// <summary>Reported by Windows itself (pending security update) or matched by file hash.</summary>
    Likely,
    /// <summary>Name-based match only; the installed version could not be checked.</summary>
    Possible,
}

/// <summary>One security issue found on this PC, mapped from public data (NVD, CISA KEV, LOLDrivers, Windows Update).</summary>
public sealed record SecurityFinding
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required FindingCategory Category { get; init; }

    public required FindingSeverity Severity { get; init; }

    public MatchConfidence Confidence { get; init; } = MatchConfidence.Confirmed;

    /// <summary>App, driver, update or component the finding is about.</summary>
    public required string AffectedName { get; init; }

    public string? InstalledVersion { get; init; }

    /// <summary>First version that fixes all listed CVEs, when the data says so.</summary>
    public string? FixedVersion { get; init; }

    public IReadOnlyList<string> CveIds { get; init; } = [];

    /// <summary>At least one CVE is in the CISA Known Exploited Vulnerabilities catalog.</summary>
    public bool KnownExploited { get; init; }

    /// <summary>CISA lists known ransomware use for at least one CVE.</summary>
    public bool RansomwareUse { get; init; }

    /// <summary>The affected program or driver is running/loaded right now.</summary>
    public bool IsRunning { get; init; }

    public double? CvssScore { get; init; }

    public required string Summary { get; init; }

    public IReadOnlyList<string> Steps { get; init; } = [];

    public IReadOnlyList<RemediationLink> Links { get; init; } = [];

    /// <summary>Data source(s) the finding comes from, shown to the user.</summary>
    public required string Source { get; init; }

    /// <summary><see cref="SoftwareItem.Key"/> when an app update can fix it from inside AutoUpdater.</summary>
    public string? SoftwareKey { get; init; }

    /// <summary>Install folder, used to detect whether the app is running.</summary>
    public string? InstallLocation { get; init; }
}

public enum PqcStatus
{
    Ready,
    Partial,
    NotReady,
    /// <summary>Shown for context; not counted in the score.</summary>
    Informational,
    /// <summary>Component not present on this PC; not counted.</summary>
    NotApplicable,
}

/// <summary>One post-quantum cryptography readiness check.</summary>
public sealed record PqcCheck
{
    public required string Id { get; init; }

    /// <summary>"Operating system", "Network software", "Developer runtimes", "Keys & certificates", "Hardware".</summary>
    public required string Area { get; init; }

    public required string Title { get; init; }

    public required PqcStatus Status { get; init; }

    public required string Detail { get; init; }

    public string? Recommendation { get; init; }

    /// <summary>What was inspected (versions, paths, algorithm names) so users can verify the result.</summary>
    public IReadOnlyList<string> Evidence { get; init; } = [];
}

/// <summary>Freshness and health of one public data source.</summary>
public sealed record SecuritySourceStatus(string Name, DateTimeOffset? UpdatedAt, int ItemCount, string? Error);

public sealed record SecurityReport
{
    public IReadOnlyList<SecurityFinding> Findings { get; init; } = [];

    public IReadOnlyList<PqcCheck> PqcChecks { get; init; } = [];

    public IReadOnlyList<SecuritySourceStatus> Sources { get; init; } = [];

    public DateTimeOffset CompletedAt { get; init; }

    public int ExploitedCount => Findings.Count(f => f.KnownExploited);

    public int HighOrCriticalCount => Findings.Count(f => f.Severity >= FindingSeverity.High);

    public int RunningCount => Findings.Count(f => f.IsRunning);

    /// <summary>0-100: Ready = 1, Partial = 0.5, NotReady = 0; informational / not-applicable checks are excluded.</summary>
    public int PqcScore
    {
        get
        {
            var scored = PqcChecks.Where(c => c.Status is PqcStatus.Ready or PqcStatus.Partial or PqcStatus.NotReady).ToList();
            if (scored.Count == 0)
            {
                return 0;
            }

            var points = scored.Sum(c => c.Status switch { PqcStatus.Ready => 1.0, PqcStatus.Partial => 0.5, _ => 0.0 });
            return (int)Math.Round(points * 100 / scored.Count);
        }
    }
}

/// <summary>What the security scan inspects (taken from the regular scan, so nothing is collected twice).</summary>
public sealed record SecurityScanInput(
    IReadOnlyList<SoftwareItem> Software,
    IReadOnlyList<DriverItem> Drivers,
    HardwareInventory? Inventory,
    WindowsUpdateStatus? WindowsUpdate);

public interface ISecurityScanner
{
    Task<SecurityReport> ScanAsync(SecurityScanInput input, IProgress<string>? progress, CancellationToken cancellationToken);
}
