namespace AutoUpdater.Core.Models;

public enum BiosAdvisoryStatus
{
    /// <summary>No reference data: user must verify on the vendor portal.</summary>
    Unknown,
    /// <summary>Reference catalog lists this version (or older) as latest.</summary>
    UpToDate,
    /// <summary>Reference catalog lists a newer version.</summary>
    UpdateListed,
    /// <summary>No reference data and firmware is old enough that checking is recommended.</summary>
    CheckRecommended,
    /// <summary>Virtual machine: firmware belongs to the host hypervisor.</summary>
    ManagedByHost,
}

/// <summary>A highlighted category of fixes a firmware update typically brings.</summary>
public sealed record BiosHighlight(string Category, string Description);

/// <summary>
/// Informational-only BIOS/UEFI advisory. The application NEVER flashes firmware;
/// this record only carries guidance for the user to act on independently.
/// </summary>
public sealed record BiosAdvisory
{
    public required BiosAdvisoryStatus Status { get; init; }

    public string? CurrentVersion { get; init; }

    public DateTime? CurrentReleaseDate { get; init; }

    public int? AgeDays { get; init; }

    public string? LatestKnownVersion { get; init; }

    public DateTime? LatestKnownReleaseDate { get; init; }

    public string? VendorName { get; init; }

    public string? BoardOrModel { get; init; }

    /// <summary>Official support portal for the vendor (from Data/bios-vendors.json), if known.</summary>
    public string? SupportUrl { get; init; }

    public string? VendorFlashTool { get; init; }

    public required string Summary { get; init; }

    public IReadOnlyList<BiosHighlight> Highlights { get; init; } = [];

    public IReadOnlyList<string> PreparationSteps { get; init; } = [];

    public IReadOnlyList<string> FlashSteps { get; init; } = [];

    /// <summary>Profile-specific warnings (AC power, UPS, host-managed firmware...).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Always true. Present so UI and tests can assert the safety rule explicitly.</summary>
    public bool IsInformationalOnly => true;
}
