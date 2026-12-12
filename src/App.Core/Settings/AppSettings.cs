using System.Text.Json;
using System.Text.Json.Serialization;
using AutoUpdater.Core.Models;

namespace AutoUpdater.Core.Settings;

/// <summary>User settings persisted as JSON in %LocalAppData%\AutoUpdater\settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>Simulate every install/update/driver/restore-point action without changing the system.</summary>
    public bool DryRun { get; set; }

    /// <summary>Diagnostic override for the detected form factor. Null = auto-detect.</summary>
    public DeviceProfile? ProfileOverride { get; set; }

    /// <summary>Item ids or names that are hidden from "Update all" and from update lists.</summary>
    public List<string> ExcludedIds { get; set; } = [];

    /// <summary>Item id -> pinned version. Pinned items are not updated.</summary>
    public Dictionary<string, string> PinnedVersions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool EnableChocolatey { get; set; } = true;

    public bool EnableScoop { get; set; } = true;

    /// <summary>Pass --include-unknown to winget (packages whose installed version cannot be determined).</summary>
    public bool IncludeUnknownVersions { get; set; }

    public bool CreateRestorePointBeforeDrivers { get; set; } = true;

    public int MaxRetries { get; set; } = 3;

    /// <summary>Minimum battery percentage for driver installs on battery-powered devices (AC is still required).</summary>
    public int MinimumBatteryPercent { get; set; } = 50;

    /// <summary>Folders scanned for portable applications (one level deep).</summary>
    public List<string> PortableFolders { get; set; } = [];

    /// <summary>Optional path to a BIOS reference catalog JSON (see docs/samples/bios-reference.sample.json).</summary>
    public string? BiosCatalogPath { get; set; }

    /// <summary>Run the security check (vulnerabilities + PQC readiness) after each scan.</summary>
    public bool EnableSecurityScan { get; set; } = true;

    /// <summary>
    /// Look up installed app versions in the NVD API. Sends product name + version only (e.g. "7-zip:7-zip:24.07"),
    /// never the full app list or anything identifying the user. Off = only downloaded feeds are used.
    /// </summary>
    public bool EnableNvdLookups { get; set; } = true;

    /// <summary>App colour theme: "System" (follow Windows), "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    /// <summary>
    /// GitHub repository that publishes AutoUpdater releases, written as <c>owner/name</c>.
    /// Empty disables the in-app upgrade check. The app downloads that repo's latest release,
    /// checks it against SHA256SUMS.txt, then launches the installer.
    /// </summary>
    public string? UpdateRepository { get; set; }

    /// <summary>Microsoft.Extensions.Logging level name: Trace, Debug, Information, Warning, Error.</summary>
    public string LogLevel { get; set; } = "Information";

    public bool IsExcluded(SoftwareItem item) =>
        ExcludedIds.Any(x => string.Equals(x, item.Id, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(x, item.Name, StringComparison.OrdinalIgnoreCase));

    public bool IsPinned(SoftwareItem item) => PinnedVersions.ContainsKey(item.Id);
}

public interface ISettingsStore
{
    AppSettings Current { get; }

    event EventHandler? Changed;

    void Save();
}

/// <summary>JSON-backed settings with environment-variable overrides applied on load.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string path;

    public JsonSettingsStore(AppPaths paths, IReadOnlyDictionary<string, string?>? environment = null)
    {
        path = Path.Combine(paths.LocalDataDirectory, "settings.json");
        Current = Load(path);
        EnvironmentOverrides.Apply(Current, environment ?? EnvironmentOverrides.ReadProcessEnvironment());
    }

    public AppSettings Current { get; }

    public event EventHandler? Changed;

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Current, JsonOptions));
        File.Move(tmp, path, overwrite: true);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static AppSettings Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), JsonOptions) ?? new AppSettings();
                // Re-create the dictionary so lookups stay case-insensitive after deserialization.
                loaded.PinnedVersions = new Dictionary<string, string>(loaded.PinnedVersions, StringComparer.OrdinalIgnoreCase);
                return loaded;
            }
        }
        catch (JsonException)
        {
            // Corrupt settings file: fall back to defaults rather than failing to start.
        }

        return new AppSettings();
    }
}

/// <summary>
/// Optional environment variable overrides (see .env.example). None of them are secrets.
/// </summary>
public static class EnvironmentOverrides
{
    public const string DryRun = "AUTOUPDATER_DRY_RUN";
    public const string Profile = "AUTOUPDATER_PROFILE";
    public const string LogLevel = "AUTOUPDATER_LOG_LEVEL";
    public const string BiosCatalog = "AUTOUPDATER_BIOS_CATALOG";
    public const string DisableChocolatey = "AUTOUPDATER_DISABLE_CHOCOLATEY";
    public const string DisableScoop = "AUTOUPDATER_DISABLE_SCOOP";
    public const string DataDir = "AUTOUPDATER_DATA_DIR";

    /// <summary>GitHub <c>owner/name</c> used by the in-app upgrade check. Overrides the saved setting.</summary>
    public const string UpdateRepository = "AUTOUPDATER_UPDATE_REPOSITORY";

    /// <summary>Optional NVD API key (raises the NVD rate limit). A secret: read from the environment only, never saved or logged.</summary>
    public const string NvdApiKey = "AUTOUPDATER_NVD_API_KEY";

    public static IReadOnlyDictionary<string, string?> ReadProcessEnvironment() =>
        new[] { DryRun, Profile, LogLevel, BiosCatalog, DisableChocolatey, DisableScoop, DataDir, UpdateRepository }
            .ToDictionary(k => k, Environment.GetEnvironmentVariable);

    public static void Apply(AppSettings settings, IReadOnlyDictionary<string, string?> env)
    {
        if (IsTrue(env, DryRun))
        {
            settings.DryRun = true;
        }

        if (env.TryGetValue(Profile, out var p) && Enum.TryParse<DeviceProfile>(p, ignoreCase: true, out var profile))
        {
            settings.ProfileOverride = profile;
        }

        if (env.TryGetValue(LogLevel, out var lvl) && !string.IsNullOrWhiteSpace(lvl))
        {
            settings.LogLevel = lvl.Trim();
        }

        if (env.TryGetValue(BiosCatalog, out var cat) && !string.IsNullOrWhiteSpace(cat))
        {
            settings.BiosCatalogPath = cat.Trim();
        }

        if (IsTrue(env, DisableChocolatey))
        {
            settings.EnableChocolatey = false;
        }

        if (IsTrue(env, DisableScoop))
        {
            settings.EnableScoop = false;
        }

        if (env.TryGetValue(UpdateRepository, out var repo) && !string.IsNullOrWhiteSpace(repo))
        {
            settings.UpdateRepository = repo.Trim();
        }
    }

    private static bool IsTrue(IReadOnlyDictionary<string, string?> env, string key) =>
        env.TryGetValue(key, out var v) && (v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));
}
