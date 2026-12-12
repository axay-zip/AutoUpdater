namespace AutoUpdater.Core.Models;

/// <summary>Where an installed application was discovered.</summary>
public enum SoftwareSource
{
    WinGet,
    MicrosoftStore,
    Appx,
    Registry,
    Chocolatey,
    Scoop,
    Portable,
}

/// <summary>How an update for an item can be applied.</summary>
public enum UpdateMethod
{
    None,
    WinGet,
    MicrosoftStore,
    AppInstaller,
    Chocolatey,
    Scoop,
    Manual,
}

/// <summary>Whether an item can/should be updated right now.</summary>
public enum UpdateEligibility
{
    Unknown,
    UpToDate,
    UpdateAvailable,
    /// <summary>User pinned the current version; skipped by "Update all".</summary>
    Pinned,
    /// <summary>User excluded the item from scans/updates.</summary>
    Excluded,
    /// <summary>An update exists or may exist but no silent package is available.</summary>
    ManualOnly,
    /// <summary>Group policy (Store disabled, install policy) prevents updating.</summary>
    PolicyBlocked,
}

/// <summary>
/// Unified, provider-independent description of an installed application.
/// Every provider normalizes its own metadata into this record.
/// </summary>
public sealed record SoftwareItem
{
    /// <summary>Provider-unique id (winget package id, package family name, registry key name, choco id...).</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Publisher { get; init; }

    public string? CurrentVersion { get; init; }

    public string? AvailableVersion { get; init; }

    public required SoftwareSource Source { get; init; }

    /// <summary>Extra origin detail for the badge, e.g. "winget" or "msstore" for WinGet items.</summary>
    public string? SourceDetail { get; init; }

    public UpdateMethod UpdateMethod { get; init; }

    public UpdateEligibility Eligibility { get; init; }

    /// <summary>Name of the <c>ISoftwareProvider</c> that owns updates for this item.</summary>
    public required string ProviderName { get; init; }

    public string? InstallLocation { get; init; }

    /// <summary>Publisher/product web page when the source reports one (used in manual remediation steps).</summary>
    public string? Homepage { get; init; }

    public bool IsMachineScope { get; init; }

    /// <summary>Other sources that reported the same application (after merge).</summary>
    public IReadOnlyList<SoftwareSource> AlsoSeenIn { get; init; } = [];

    /// <summary>Free-form note shown in the detail card (e.g. "Id truncated by winget output").</summary>
    public string? Note { get; init; }

    /// <summary>
    /// Windows icon location reported by the source, usually a Registry DisplayIcon value
    /// (an .ico/.exe path, optionally with an icon index). Null when the source has no icon.
    /// </summary>
    public string? IconPath { get; init; }

    /// <summary>Stable key used for exclusions, pins and UI selection.</summary>
    public string Key => $"{ProviderName}:{Id}";

    public bool HasUpdate => Eligibility == UpdateEligibility.UpdateAvailable;

    /// <summary>Badge text shown in the UI ("winget", "msstore", "Registry"...).</summary>
    public string SourceBadge => SourceDetail ?? Source switch
    {
        SoftwareSource.MicrosoftStore => "msstore",
        SoftwareSource.Appx => "MSIX",
        SoftwareSource.Chocolatey => "choco",
        _ => Source.ToString(),
    };
}

/// <summary>Outcome of a provider discovery pass.</summary>
public sealed record ProviderStatus(string ProviderName, bool IsAvailable, int ItemCount, string? Message)
{
    public Diagnostics.FailureDiagnosis? Diagnosis { get; init; }
}

/// <summary>Result of a full software scan across all providers.</summary>
public sealed record SoftwareScanResult(
    IReadOnlyList<SoftwareItem> Items,
    IReadOnlyList<ProviderStatus> Providers,
    DateTimeOffset CompletedAt)
{
    public int UpdatesAvailable => Items.Count(i => i.HasUpdate);
}
