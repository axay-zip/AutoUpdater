namespace AutoUpdater.Core.Models;

public enum DriverStatus
{
    Unknown,
    UpToDate,
    UpdateAvailable,
    /// <summary>Device reports a Configuration Manager error code (yellow bang in Device Manager).</summary>
    Problem,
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

    public string Key => UpdateId ?? DeviceInstanceId ?? DeviceName;
}

public sealed record DriverScanResult(IReadOnlyList<DriverItem> Drivers, DateTimeOffset CompletedAt, string? WindowsUpdateMessage)
{
    public int UpdatesAvailable => Drivers.Count(d => d.Status == DriverStatus.UpdateAvailable);

    public int Problems => Drivers.Count(d => d.Status == DriverStatus.Problem);
}

public sealed record DriverInstallResult(bool Success, bool RebootRequired, IReadOnlyList<UpdateResult> Items);
