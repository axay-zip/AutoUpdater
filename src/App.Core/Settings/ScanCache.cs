using System.Text.Json;
using System.Text.Json.Serialization;
using AutoUpdater.Core.Models;

namespace AutoUpdater.Core.Settings;

/// <summary>
/// The last finished scan, stored beside settings so the next launch can show it immediately
/// while a fresh scan runs. Schema mismatches and corrupt files are ignored.
/// </summary>
public static class ScanCache
{
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Save(
        string path,
        DateTimeOffset scannedAt,
        SoftwareScanResult software,
        DriverScanResult drivers,
        WindowsUpdateStatus? windowsUpdate)
    {
        var document = new ScanCacheDocument
        {
            Schema = SchemaVersion,
            ScannedAt = scannedAt,
            Apps = software.Items.ToList(),
            Drivers = drivers.Drivers.ToList(),
            DriverMessage = drivers.WindowsUpdateMessage,
            WindowsUpdateLastSearch = drivers.WindowsUpdateLastSearch,
            WindowsUpdate = windowsUpdate,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(document, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public static CachedScan? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var document = JsonSerializer.Deserialize<ScanCacheDocument>(File.ReadAllText(path), JsonOptions);
            if (document is null || document.Schema != SchemaVersion)
            {
                return null;
            }

            return new CachedScan(
                new SoftwareScanResult(document.Apps, [], document.ScannedAt),
                new DriverScanResult(document.Drivers, document.ScannedAt, document.DriverMessage)
                {
                    WindowsUpdateLastSearch = document.WindowsUpdateLastSearch,
                },
                document.WindowsUpdate,
                document.ScannedAt);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public sealed class ScanCacheDocument
    {
        public int Schema { get; set; }

        public DateTimeOffset ScannedAt { get; set; }

        public List<SoftwareItem> Apps { get; set; } = [];

        public List<DriverItem> Drivers { get; set; } = [];

        public string? DriverMessage { get; set; }

        public DateTime? WindowsUpdateLastSearch { get; set; }

        public WindowsUpdateStatus? WindowsUpdate { get; set; }
    }
}

/// <summary>A scan cache restored into the same models the UI already binds.</summary>
public sealed record CachedScan(
    SoftwareScanResult Software,
    DriverScanResult Drivers,
    WindowsUpdateStatus? WindowsUpdate,
    DateTimeOffset ScannedAt);
