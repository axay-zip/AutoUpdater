using System.Text.RegularExpressions;

namespace AutoUpdater.Core.Orchestration;

/// <summary>
/// Lenient version comparison for vendor strings ("1.2.10" &gt; "1.2.9", "F15" &lt; "F16", "3024" &gt; "2613").
/// Compares numeric groups numerically, non-numeric text ordinally.
/// </summary>
public static partial class VersionComparer
{
    public static int Compare(string? a, string? b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (string.IsNullOrWhiteSpace(a))
        {
            return -1;
        }

        if (string.IsNullOrWhiteSpace(b))
        {
            return 1;
        }

        var pa = TokenRegex().Matches(a).Select(m => m.Value).ToArray();
        var pb = TokenRegex().Matches(b).Select(m => m.Value).ToArray();
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : "0";
            var y = i < pb.Length ? pb[i] : "0";
            int c;
            if (ulong.TryParse(x, out var nx) && ulong.TryParse(y, out var ny))
            {
                c = nx.CompareTo(ny);
            }
            else
            {
                c = string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            }

            if (c != 0)
            {
                return c;
            }
        }

        return 0;
    }

    [GeneratedRegex(@"\d+|[A-Za-z]+")]
    private static partial Regex TokenRegex();
}
