using System.Text.Json;

namespace AutoUpdater.Security.Feeds;

/// <summary>One entry of the CISA Known Exploited Vulnerabilities catalog (CC0 1.0).</summary>
public sealed record KevEntry(
    string CveId,
    string VendorProject,
    string Product,
    string VulnerabilityName,
    DateOnly? DateAdded,
    string? RequiredAction,
    bool KnownRansomwareUse);

/// <summary>
/// CISA KEV catalog: vulnerabilities confirmed to be exploited in the wild.
/// Source: https://www.cisa.gov/known-exploited-vulnerabilities-catalog (JSON feed, CC0 1.0).
/// </summary>
public sealed class KevCatalog
{
    public static readonly Uri FeedUrl = new("https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json");

    private readonly Dictionary<string, KevEntry> byCve;

    public KevCatalog(IEnumerable<KevEntry> entries)
    {
        Entries = entries.ToList();
        byCve = Entries.GroupBy(e => e.CveId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
    }

    public static KevCatalog Empty { get; } = new([]);

    public IReadOnlyList<KevEntry> Entries { get; }

    public string? CatalogVersion { get; private init; }

    public bool TryGet(string cveId, out KevEntry entry) => byCve.TryGetValue(cveId, out entry!);

    public static KevCatalog Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<KevEntry>();
        if (root.TryGetProperty("vulnerabilities", out var vulns) && vulns.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in vulns.EnumerateArray())
            {
                var cve = Str(v, "cveID");
                if (cve is null)
                {
                    continue;
                }

                list.Add(new KevEntry(
                    cve,
                    Str(v, "vendorProject") ?? string.Empty,
                    Str(v, "product") ?? string.Empty,
                    Str(v, "vulnerabilityName") ?? cve,
                    DateOnly.TryParse(Str(v, "dateAdded"), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null,
                    Str(v, "requiredAction"),
                    string.Equals(Str(v, "knownRansomwareCampaignUse"), "Known", StringComparison.OrdinalIgnoreCase)));
            }
        }

        return new KevCatalog(list) { CatalogVersion = Str(root, "catalogVersion") };
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
