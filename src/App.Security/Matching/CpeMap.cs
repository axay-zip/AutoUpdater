using System.Text.Json;

namespace AutoUpdater.Security.Matching;

/// <summary>Maps an installed app to its NVD product id (CPE vendor:product).</summary>
/// <param name="Names">Lower-case fragments; one must appear in the app's display name.</param>
/// <param name="Publisher">Optional lower-case fragment that must appear in the publisher.</param>
/// <param name="Exclude">Fragments that rule the app out (e.g. "update helper").</param>
/// <param name="Exact">
/// When true the display name must BE one of <paramref name="Names"/> (optionally followed by a version or an
/// architecture in brackets), not merely contain it: "Microsoft Edge" must not match "Microsoft Edge For Game Bar".
/// </param>
public sealed record CpeMapEntry(string Vendor, string Product, string[] Names, string? Publisher, string[]? Exclude, bool Exact = false);

/// <summary>
/// Curated app → NVD product id table (Data/cpe-map.json). Every vendor:product in the table was checked to exist in
/// the NVD CPE dictionary when it was added. Name matching is deliberately strict: a wrong match would report
/// vulnerabilities for the wrong product.
/// </summary>
public sealed class CpeMap
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip };

    public CpeMap(IReadOnlyList<CpeMapEntry> entries) => Entries = entries;

    public IReadOnlyList<CpeMapEntry> Entries { get; }

    public static CpeMap Load(string path) =>
        new(File.Exists(path) ? JsonSerializer.Deserialize<CpeMapFile>(File.ReadAllText(path), Options)?.Entries ?? [] : []);

    public static CpeMap Parse(string json) => new(JsonSerializer.Deserialize<CpeMapFile>(json, Options)?.Entries ?? []);

    public CpeMapEntry? Find(string name, string? publisher)
    {
        var n = name.ToLowerInvariant();
        var p = (publisher ?? string.Empty).ToLowerInvariant();
        return Entries.FirstOrDefault(e =>
            e.Names.Any(x => e.Exact ? IsExactName(n.Trim(), x) : n.Contains(x, StringComparison.Ordinal)) &&
            (e.Publisher is null || p.Contains(e.Publisher, StringComparison.Ordinal)) &&
            !(e.Exclude ?? []).Any(x => n.Contains(x, StringComparison.Ordinal)));
    }

    /// <summary>"google chrome", "google chrome 131.0" and "google chrome (x64)" match "google chrome"; "google chrome beta helper" does not.</summary>
    private static bool IsExactName(string name, string expected)
    {
        if (name == expected)
        {
            return true;
        }

        if (!name.StartsWith(expected + " ", StringComparison.Ordinal))
        {
            return false;
        }

        var rest = name[(expected.Length + 1)..];
        return rest.Length > 0 && (char.IsDigit(rest[0]) || rest[0] == '(' || rest[0] == 'v' && rest.Length > 1 && char.IsDigit(rest[1]));
    }

    private sealed record CpeMapFile(List<CpeMapEntry> Entries);
}
