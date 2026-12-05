namespace AutoUpdater.Core.Diagnostics;

/// <summary>Which step of the pipeline failed.</summary>
public enum FailureStage
{
    Check,
    Download,
    Verify,
    Install,
    Prerequisite,
}

public enum FailureItemKind
{
    Application,
    Driver,
    Provider,
}

/// <summary>Root-cause categories surfaced to the user. Never shown as a raw code alone.</summary>
public enum FailureCategory
{
    Unknown,
    NetworkTimeout,
    NetworkUnavailable,
    ProxyOrTlsBlocked,
    HashMismatch,
    SignatureInvalid,
    AppRunningFileLocked,
    InteractiveInstallerRequired,
    PermissionDenied,
    UacDeclined,
    StoreOrAppInstallerMissing,
    PolicyBlocked,
    NoSilentPackage,
    NoApplicableUpdate,
    PackageNotFound,
    AnotherInstallInProgress,
    DiskFull,
    RebootRequired,
    DependencyMissing,
    WindowsUpdateServiceUnavailable,
    DriverNotApplicable,
    PowerRequirementNotMet,
    /// <summary>A driver offer or record refers to hardware that is not on this PC.</summary>
    DeviceNotPresent,
    Cancelled,
}

/// <summary>Everything known about a failure. Built by providers/orchestrators, consumed by the engine.</summary>
public sealed record FailureContext
{
    public FailureItemKind Kind { get; init; } = FailureItemKind.Application;

    public required string ItemName { get; init; }

    public string? ItemId { get; init; }

    /// <summary>Provider/source name: "winget", "msstore", "Chocolatey", "Scoop", "Registry", "Windows Update"...</summary>
    public string? Source { get; init; }

    public string? Publisher { get; init; }

    public string? Homepage { get; init; }

    /// <summary>Device class for drivers (Display, Net...).</summary>
    public string? DeviceClass { get; init; }

    public FailureStage Stage { get; init; } = FailureStage.Install;

    public int? ExitCode { get; init; }

    public string? Output { get; init; }

    public Exception? Exception { get; init; }
}

/// <summary>A clickable link shown in the remediation drawer (ms-settings:, ms-windows-store:, https:).</summary>
public sealed record RemediationLink(string Label, string Uri);

/// <summary>Plain-language explanation + numbered manual steps for one failure.</summary>
public sealed record FailureDiagnosis
{
    public required FailureCategory Category { get; init; }

    /// <summary>One-line headline, e.g. "Application is running — installer files are locked".</summary>
    public required string Title { get; init; }

    /// <summary>Plain-language explanation of why it failed and what state the system is in.</summary>
    public required string Explanation { get; init; }

    /// <summary>Numbered, item-specific manual remediation steps.</summary>
    public required IReadOnlyList<string> Steps { get; init; }

    /// <summary>Human readable code, e.g. "0x80070020 (ERROR_SHARING_VIOLATION)". Never shown without Title/Explanation.</summary>
    public string? CodeDisplay { get; init; }

    /// <summary>True when an automatic retry is reasonable (network blips, install-in-progress...).</summary>
    public bool IsTransient { get; init; }

    public bool SuggestElevation { get; init; }

    public bool SuggestCloseApp { get; init; }

    public IReadOnlyList<RemediationLink> Links { get; init; } = [];

    public FailureStage Stage { get; init; }
}

/// <summary>Maps failures to a root cause and manual remediation steps.</summary>
public interface IFailureDiagnosticEngine
{
    FailureDiagnosis Diagnose(FailureContext context);
}
