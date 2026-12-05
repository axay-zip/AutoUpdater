using System.Text.Json;

namespace AutoUpdater.Security.Feeds;

/// <summary>A LOLDrivers entry matched by file hash.</summary>
/// <param name="Category">"vulnerable driver" or "malicious".</param>
public sealed record LolDriverHit(string Id, string Name, string Category);

/// <summary>
/// LOLDrivers (Living Off The Land Drivers, https://www.loldrivers.io, Apache-2.0): Windows drivers known to be
/// vulnerable or abused by attackers, listed by SHA-256. The feed has keys that differ only by case, so it is read
/// with JsonDocument and only the needed fields are extracted.
/// </summary>
public sealed class LolDriversCatalog
{
    public static readonly Uri FeedUrl = new("https://www.loldrivers.io/api/drivers.json");

    private readonly Dictionary<string, LolDriverHit> bySha256;

    private LolDriversCatalog(Dictionary<string, LolDriverHit> bySha256, int driverCount)
    {
        this.bySha256 = bySha256;
        DriverCount = driverCount;
    }

    public static LolDriversCatalog Empty { get; } = new(new Dictionary<string, LolDriverHit>(StringComparer.OrdinalIgnoreCase), 0);

    public int DriverCount { get; }

    public int SampleCount => bySha256.Count;

    public bool TryMatch(string sha256, out LolDriverHit hit) => bySha256.TryGetValue(sha256, out hit!);

    public static LolDriversCatalog Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        var map = new Dictionary<string, LolDriverHit>(StringComparer.OrdinalIgnoreCase);
        var drivers = 0;
        foreach (var driver in doc.RootElement.EnumerateArray())
        {
            drivers++;
            var id = Str(driver, "Id") ?? "unknown";
            var category = Str(driver, "Category") ?? "vulnerable driver";
            var tagName = driver.TryGetProperty("Tags", out var tags) && tags.ValueKind == JsonValueKind.Array
                ? tags.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()).FirstOrDefault()
                : null;

            if (!driver.TryGetProperty("KnownVulnerableSamples", out var samples) || samples.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var sample in samples.EnumerateArray())
            {
                if (Str(sample, "SHA256") is { Length: 64 } sha)
                {
                    map.TryAdd(sha, new LolDriverHit(id, Str(sample, "Filename") is { Length: > 0 } f ? f : tagName ?? id, category));
                }
            }
        }

        return new LolDriversCatalog(map, drivers);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
