namespace AutoUpdater.Core.Models;

public enum DriverStatus
{
    Unknown,
    UpToDate,
    UpdateAvailable,
    /// <summary>Device reports a Configuration Manager error code (yellow bang in Device Manager).</summary>
    Problem,
    /// <summary>Windows Update offers a driver, but no device with that hardware id exists on this PC.</summary>
    NotDetected,
}

/// <summary>Whether the device behind a driver entry is actually on this PC right now.</summary>
public enum DevicePresence
{
    /// <summary>Device is connected (listed by Win32_PnPEntity).</summary>
    Present,
    /// <summary>A driver is still installed, but the device is not connected (removed or unplugged hardware).</summary>
    NotConnected,
    /// <summary>Only Windows Update knows about it: no installed driver or device record matches its hardware id.</summary>
    NotDetected,
}

/// <summary>An installed device driver, optionally paired with an available update.</summary>
public sealed record DriverItem
{
    public required string DeviceName { get; init; }

    /// <summary>Device setup class, e.g. Display, Net, System, MEDIA, HIDClass.</summary>
    public string? DeviceClass { get; init; }

    /// <summary>PnP device instance id (may be null for Windows Update-only entries).</summary>
    public string? DeviceInstanceId { get; init; }

    public string? HardwareId { get; init; }

    public string? CurrentVersion { get; init; }

    public DateTime? CurrentDate { get; init; }

    public string? DriverProvider { get; init; }

    public string? InfName { get; init; }

    public string? AvailableVersion { get; init; }

    public DateTime? AvailableDate { get; init; }

    /// <summary>"Windows Update", "OEM tool", or null when no source is known.</summary>
    public string? UpdateSource { get; init; }

    /// <summary>Windows Update Agent update id (used to install the update).</summary>
    public string? UpdateId { get; init; }

    public string? UpdateTitle { get; init; }

    public DriverStatus Status { get; init; }

    /// <summary>Configuration Manager error code when <see cref="Status"/> is Problem.</summary>
    public int? ProblemCode { get; init; }

    /// <summary>Lower number = more important for the current device profile.</summary>
    public int Priority { get; init; } = 100;

    public bool IsSigned { get; init; } = true;

    public DevicePresence Presence { get; init; } = DevicePresence.Present;

    /// <summary>Plain-language description of where this entry comes from (shown so users can spot stale data).</summary>
    public string DataSource { get; init; } = string.Empty;

    /// <summary>True when installing this update makes sense: an offer for a device that is connected.</summary>
    public bool IsActionable => Status == DriverStatus.UpdateAvailable && Presence == DevicePresence.Present && UpdateId is not null;

    public string Key => UpdateId ?? DeviceInstanceId ?? DeviceName;
}

/// <param name="Drivers">All entries, including not-connected devices and offers without a device.</param>
/// <param name="CompletedAt">When AutoUpdater queried WMI and Windows Update.</param>
/// <param name="WindowsUpdateMessage">Set when the Windows Update search failed.</param>
public sealed record DriverScanResult(IReadOnlyList<DriverItem> Drivers, DateTimeOffset CompletedAt, string? WindowsUpdateMessage)
{
    /// <summary>Windows' own last successful update check (Automatic Updates), if known.</summary>
    public DateTime? WindowsUpdateLastSearch { get; init; }

    public int UpdatesAvailable => Drivers.Count(d => d.IsActionable);

    public int Problems => Drivers.Count(d => d.Status == DriverStatus.Problem);

    public int NotDetectedOffers => Drivers.Count(d => d.Status == DriverStatus.NotDetected);
}

public sealed record DriverInstallResult(bool Success, bool RebootRequired, IReadOnlyList<UpdateResult> Items);

/// <summary>A pending (offered, not installed) Windows update as described by Windows Update Agent.</summary>
/// <param name="MsrcSeverity">Microsoft rating: Critical, Important, Moderate, Low, or null for non-security updates.</param>
public sealed record PendingWindowsUpdate(string Title, string? MsrcSeverity, IReadOnlyList<string> CveIds, IReadOnlyList<string> KbIds);

/// <summary>State of Windows Update itself (shown on the System Info page).</summary>
public sealed record WindowsUpdateStatus
{
    /// <summary>Titles of software/quality updates that are offered but not installed (hidden updates excluded).</summary>
    public IReadOnlyList<string> PendingUpdates { get; init; } = [];

    public int PendingCount => PendingUpdates.Count;

    /// <summary>Pending updates with Microsoft's severity rating, CVE ids and KB numbers (from Windows Update itself).</summary>
    public IReadOnlyList<PendingWindowsUpdate> PendingDetails { get; init; } = [];

    public bool RebootPending { get; init; }

    /// <summary>Windows' own last successful check for updates.</summary>
    public DateTime? LastSearchSuccess { get; init; }

    /// <summary>Windows' own last successful installation.</summary>
    public DateTime? LastInstallSuccess { get; init; }

    public DateTimeOffset CheckedAt { get; init; }

    /// <summary>Set when the status could not be read (service disabled, policy, offline).</summary>
    public string? Error { get; init; }
}
