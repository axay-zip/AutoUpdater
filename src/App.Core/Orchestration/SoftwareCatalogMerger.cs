using System.Text;
using System.Text.RegularExpressions;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;

namespace AutoUpdater.Core.Orchestration;

/// <summary>
/// Merges items reported by several providers into one list. The same app (e.g. found in the Registry AND by winget)
/// becomes a single row; the entry that can actually update it wins, other sources are kept in AlsoSeenIn.
/// Then applies the user's exclusion and pin lists.
/// </summary>
public static partial class SoftwareCatalogMerger
{
    public static IReadOnlyList<SoftwareItem> Merge(
        IEnumerable<(SoftwareItem Item, int Priority)> reported,
        AppSettings settings)
    {
        var byKey = new Dictionary<string, (SoftwareItem Item, int Priority)>(StringComparer.Ordinal);

        foreach (var (item, priority) in reported.OrderBy(r => r.Priority))
        {
            var key = NormalizeName(item.Name);
            if (key.Length == 0)
            {
                continue;
            }

            if (!byKey.TryGetValue(key, out var existing))
            {
                byKey[key] = (item, priority);
                continue;
            }

            // Prefer an entry that has an update it can apply; otherwise keep the higher-priority one.
            var preferNew = item.HasUpdate && item.UpdateMethod != UpdateMethod.Manual && !existing.Item.HasUpdate;
            var winner = preferNew ? item : existing.Item;
            var loser = preferNew ? existing.Item : item;
            var also = winner.AlsoSeenIn.Concat(loser.AlsoSeenIn).Append(loser.Source)
                .Where(s => s != winner.Source).Distinct().ToArray();
            byKey[key] = (winner with
            {
                AlsoSeenIn = also,
                Publisher = winner.Publisher ?? loser.Publisher,
                Homepage = winner.Homepage ?? loser.Homepage,
                InstallLocation = winner.InstallLocation ?? loser.InstallLocation,
                IconPath = winner.IconPath ?? loser.IconPath,
            }, preferNew ? priority : existing.Priority);
        }

        return byKey.Values
            .Select(v => ApplyUserLists(v.Item, settings))
            .OrderByDescending(i => i.HasUpdate)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static SoftwareItem ApplyUserLists(SoftwareItem item, AppSettings settings)
    {
        if (settings.IsExcluded(item))
        {
            return item with { Eligibility = UpdateEligibility.Excluded };
        }

        if (settings.IsPinned(item) && item.Eligibility == UpdateEligibility.UpdateAvailable)
        {
            return item with { Eligibility = UpdateEligibility.Pinned };
        }

        return item;
    }

    /// <summary>
    /// "Mozilla Firefox (x64 en-US)" and "Mozilla Firefox 133.0" both become "mozillafirefox".
    /// </summary>
    public static string NormalizeName(string name)
    {
        var s = ParenthesesRegex().Replace(name, " ");
        s = VersionTokenRegex().Replace(s, " ");
        s = ArchTokenRegex().Replace(s, " ");
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex ParenthesesRegex();

    [GeneratedRegex(@"\bv?\d+(\.\d+)+\b", RegexOptions.IgnoreCase)]
    private static partial Regex VersionTokenRegex();

    [GeneratedRegex(@"\b(x64|x86|arm64|64-bit|32-bit|64 bit|32 bit)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ArchTokenRegex();
}
