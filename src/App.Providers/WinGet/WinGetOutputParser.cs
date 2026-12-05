using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AutoUpdater.Providers.WinGet;

/// <summary>One row of a `winget list` / `winget upgrade` table.</summary>
public sealed record WinGetRow(string Name, string Id, string Version, string? Available, string? Source)
{
    /// <summary>winget shortened the id with "…" (narrow output); the id cannot be used for an exact upgrade.</summary>
    public bool IdTruncated => Id.EndsWith('…');

    /// <summary>Row came from the "require explicit targeting" table (pinned in winget).</summary>
    public bool RequiresExplicitTarget { get; init; }
}

/// <summary>
/// Parses winget's fixed-width table output. Column boundaries come from the header line (the line above the
/// "-----" separator). Headers are localized, so columns are mapped by English name when present, otherwise by position.
/// Wide (East Asian) characters occupy two console cells and are handled when slicing columns.
/// </summary>
public static partial class WinGetOutputParser
{
    private static readonly string[] EnglishHeaders = ["Name", "Id", "Version", "Available", "Source"];

    public static IReadOnlyList<WinGetRow> Parse(string output)
    {
        var rows = new List<WinGetRow>();
        var lines = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(CleanLine).ToList();
        var explicitSection = false;

        for (var i = 0; i < lines.Count - 1; i++)
        {
            if (lines[i].Contains("explicit targeting", StringComparison.OrdinalIgnoreCase))
            {
                explicitSection = true;
            }

            if (!IsSeparator(lines[i + 1]) || string.IsNullOrWhiteSpace(lines[i]))
            {
                continue;
            }

            var header = ToCells(lines[i]);
            var starts = ColumnStarts(header);
            var map = MapColumns(lines[i], starts.Count);
            if (map is null)
            {
                continue;
            }

            // Data rows until a blank line or the next table.
            var j = i + 2;
            for (; j < lines.Count; j++)
            {
                var line = lines[j];
                if (string.IsNullOrWhiteSpace(line) || (j + 1 < lines.Count && IsSeparator(lines[j + 1])))
                {
                    break;
                }

                var cells = ToCells(line);
                if (cells.Count <= starts[map.Value.Version])
                {
                    continue; // footer such as "3 upgrades available."
                }

                string Col(int index) => index < 0 ? string.Empty : Slice(cells, starts[index], index + 1 < starts.Count ? starts[index + 1] : cells.Count);

                var id = Col(map.Value.Id);
                var version = Col(map.Value.Version);
                if (id.Length == 0 || id.Contains(' ', StringComparison.Ordinal) || version.Length == 0)
                {
                    continue;
                }

                var available = Col(map.Value.Available);
                var source = Col(map.Value.Source);
                rows.Add(new WinGetRow(Col(map.Value.Name), id, version, available.Length == 0 ? null : available, source.Length == 0 ? null : source)
                {
                    RequiresExplicitTarget = explicitSection,
                });
            }

            i = j - 1;
        }

        return rows;
    }

    /// <summary>Extracts a 0-100 percentage from a winget progress line ("1.00 MB / 5.00 MB" or "45%").</summary>
    public static double? TryParseProgress(string line)
    {
        var m = SizeProgressRegex().Match(line);
        if (m.Success)
        {
            var done = ToBytes(m.Groups["a"].Value, m.Groups["au"].Value);
            var total = ToBytes(m.Groups["b"].Value, m.Groups["bu"].Value);
            return total > 0 ? Math.Clamp(done * 100.0 / total, 0, 100) : null;
        }

        var p = PercentRegex().Match(line);
        return p.Success && double.TryParse(p.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) ? Math.Clamp(pct, 0, 100) : null;
    }

    private static double ToBytes(string number, string unit)
    {
        var n = double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture);
        return unit.ToUpperInvariant() switch
        {
            "KB" => n * 1024,
            "MB" => n * 1024 * 1024,
            "GB" => n * 1024 * 1024 * 1024,
            _ => n,
        };
    }

    /// <summary>Removes the spinner/progress text winget overwrites with '\r' and any ANSI escape codes.</summary>
    private static string CleanLine(string line)
    {
        var lastCr = line.LastIndexOf('\r');
        var s = lastCr >= 0 ? line[(lastCr + 1)..] : line;
        return AnsiRegex().Replace(s, string.Empty).TrimEnd();
    }

    private static bool IsSeparator(string line)
    {
        var t = line.Trim();
        return t.Length >= 10 && t.All(c => c == '-' || c == '─');
    }

    private static (int Name, int Id, int Version, int Available, int Source)? MapColumns(string headerLine, int count)
    {
        var tokens = headerLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == count && EnglishHeaders.Contains(tokens[0]) && tokens.Contains("Id"))
        {
            int Idx(string h) => Array.IndexOf(tokens, h);
            return (Idx("Name"), Idx("Id"), Idx("Version"), Idx("Available"), Idx("Source"));
        }

        // Localized header: rely on winget's fixed column order.
        return count switch
        {
            5 => (0, 1, 2, 3, 4),
            4 => (0, 1, 2, -1, 3),
            3 => (0, 1, 2, -1, -1),
            _ => null,
        };
    }

    private static List<int> ColumnStarts(List<char> header)
    {
        var starts = new List<int>();
        for (var p = 0; p < header.Count; p++)
        {
            if (header[p] != ' ' && header[p] != '\0' && (p == 0 || header[p - 1] == ' '))
            {
                starts.Add(p);
            }
        }

        return starts;
    }

    /// <summary>Expands a string to console cells: wide characters take two cells (second is '\0').</summary>
    private static List<char> ToCells(string s)
    {
        var cells = new List<char>(s.Length + 8);
        foreach (var c in s)
        {
            cells.Add(c);
            if (IsWide(c))
            {
                cells.Add('\0');
            }
        }

        return cells;
    }

    private static string Slice(List<char> cells, int start, int end)
    {
        if (start >= cells.Count)
        {
            return string.Empty;
        }

        end = Math.Min(end, cells.Count);
        var sb = new StringBuilder(end - start);
        for (var k = start; k < end; k++)
        {
            if (cells[k] != '\0')
            {
                sb.Append(cells[k]);
            }
        }

        return sb.ToString().Trim();
    }

    private static bool IsWide(char c) =>
        (c >= 0x1100 && c <= 0x115F) || (c >= 0x2E80 && c <= 0xA4CF) || (c >= 0xAC00 && c <= 0xD7A3) ||
        (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFE30 && c <= 0xFE4F) || (c >= 0xFF00 && c <= 0xFF60) || (c >= 0xFFE0 && c <= 0xFFE6);

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex AnsiRegex();

    [GeneratedRegex(@"(?<a>\d+(\.\d+)?)\s*(?<au>[KMG]?B)\s*/\s*(?<b>\d+(\.\d+)?)\s*(?<bu>[KMG]?B)", RegexOptions.IgnoreCase)]
    private static partial Regex SizeProgressRegex();

    [GeneratedRegex(@"(\d{1,3}(\.\d+)?)\s*%")]
    private static partial Regex PercentRegex();
}
