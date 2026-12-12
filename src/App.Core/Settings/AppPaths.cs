namespace AutoUpdater.Core.Settings;

/// <summary>
/// Well-known data locations. Nothing is hardcoded to a user name or drive:
///   LocalData   = %AUTOUPDATER_DATA_DIR% or %LocalAppData%\AutoUpdater  (settings, user logs, elevation hand-off files)
///   MachineData = %ProgramData%\AutoUpdater                             (elevated worker logs)
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string? localDataOverride = null)
    {
        var overrideDir = localDataOverride ?? Environment.GetEnvironmentVariable(EnvironmentOverrides.DataDir);
        LocalDataDirectory = !string.IsNullOrWhiteSpace(overrideDir)
            ? overrideDir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoUpdater");
        MachineDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AutoUpdater");
    }

    public string LocalDataDirectory { get; }

    public string MachineDataDirectory { get; }

    public string UserLogDirectory => Path.Combine(LocalDataDirectory, "logs");

    public string MachineLogDirectory => Path.Combine(MachineDataDirectory, "logs");

    public string ElevationDirectory => Path.Combine(LocalDataDirectory, "elevation");

    /// <summary>Last completed scan, shown immediately on the next launch.</summary>
    public string ScanCachePath => Path.Combine(LocalDataDirectory, "scan-cache.json");

    /// <summary>Downloaded AutoUpdater installers (verified, then launched).</summary>
    public string UpdateDirectory => Path.Combine(LocalDataDirectory, "updates");
}
