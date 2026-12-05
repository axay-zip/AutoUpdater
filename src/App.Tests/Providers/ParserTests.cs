using AutoUpdater.Providers.PackageManagers;
using AutoUpdater.Providers.WinGet;

namespace AutoUpdater.Tests.Providers;

/// <summary>Parsers for winget / Chocolatey / Scoop text output. All package names and ids are placeholders.</summary>
public class ParserTests
{
    private static string Line(params (string Text, int Width)[] cols) =>
        string.Concat(cols.Select(c => c.Text.PadRight(c.Width))).TrimEnd();

    private static string Table(string[] headers, int[] widths, params string[][] rows)
    {
        var lines = new List<string>
        {
            Line(headers.Zip(widths).ToArray()),
            new('-', widths.Sum()),
        };
        lines.AddRange(rows.Select(r => Line(r.Zip(widths).ToArray())));
        return string.Join("\r\n", lines);
    }

    [Fact]
    public void WinGet_parses_upgrade_table_and_ignores_footer()
    {
        var output = Table(
            ["Name", "Id", "Version", "Available", "Source"], [20, 28, 10, 11, 8],
            ["Example Editor", "Contoso.ExampleEditor", "1.2.3", "1.3.0", "winget"],
            ["Sample Store App", "9ABCDEFGHJKL", "2.0", "2.1", "msstore"])
            + "\r\n2 upgrades available.\r\n";

        var rows = WinGetOutputParser.Parse(output);

        Assert.Equal(2, rows.Count);
        Assert.Equal("Contoso.ExampleEditor", rows[0].Id);
        Assert.Equal("1.2.3", rows[0].Version);
        Assert.Equal("1.3.0", rows[0].Available);
        Assert.Equal("winget", rows[0].Source);
        Assert.Equal("msstore", rows[1].Source);
    }

    [Fact]
    public void WinGet_strips_spinner_text_before_header()
    {
        var output = "\r-\r\\\r|\r" + Table(["Name", "Id", "Version", "Available", "Source"], [16, 24, 9, 11, 8],
            ["Example Tool", "Contoso.Tool", "1.0", "1.1", "winget"]);

        var row = Assert.Single(WinGetOutputParser.Parse(output));
        Assert.Equal("Example Tool", row.Name);
    }

    [Fact]
    public void WinGet_marks_explicit_targeting_section_rows()
    {
        var first = Table(["Name", "Id", "Version", "Available", "Source"], [16, 24, 9, 11, 8], ["Example Tool", "Contoso.Tool", "1.0", "1.1", "winget"]);
        var second = Table(["Name", "Id", "Version", "Available", "Source"], [16, 24, 9, 11, 8], ["Pinned Tool", "Contoso.Pinned", "2.0", "2.1", "winget"]);
        var output = $"{first}\r\n1 upgrades available.\r\n\r\nThe following packages have an upgrade available, but require explicit targeting for upgrade:\r\n{second}";

        var rows = WinGetOutputParser.Parse(output);

        Assert.Equal(2, rows.Count);
        Assert.False(rows[0].RequiresExplicitTarget);
        Assert.True(rows[1].RequiresExplicitTarget);
    }

    [Fact]
    public void WinGet_maps_localized_headers_by_position()
    {
        var output = Table(["Nom", "ID", "Version", "Disponible", "Source"], [16, 24, 9, 12, 8], ["Exemple", "Contoso.Exemple", "1.0", "1.2", "winget"]);

        var row = Assert.Single(WinGetOutputParser.Parse(output));
        Assert.Equal("Contoso.Exemple", row.Id);
        Assert.Equal("1.2", row.Available);
    }

    [Fact]
    public void WinGet_list_without_available_column_and_truncated_id()
    {
        var output = Table(["Name", "Id", "Version", "Source"], [16, 24, 9, 8],
            ["Example Tool", "Contoso.VeryLongPackag…", "1.0", "winget"],
            ["Local Only App", "ARP\\Machine\\X64\\Local", "3.0", string.Empty]);

        var rows = WinGetOutputParser.Parse(output);

        Assert.Equal(2, rows.Count);
        Assert.True(rows[0].IdTruncated);
        Assert.Null(rows[0].Available);
        Assert.Null(rows[1].Source);
    }

    [Theory]
    [InlineData("  ██████▒▒▒▒  2.50 MB / 10.0 MB", 25)]
    [InlineData("Downloading 45%", 45)]
    public void WinGet_parses_progress(string line, double expected) =>
        Assert.Equal(expected, WinGetOutputParser.TryParseProgress(line)!.Value, 1);

    [Fact]
    public void Chocolatey_parses_machine_readable_output()
    {
        var list = ChocolateyProvider.ParseList("example-tool|1.0.0\nsample.lib|2.3\nnot valid line\n").ToList();
        var outdated = ChocolateyProvider.ParseOutdated("example-tool|1.0.0|1.1.0|false\nsample.lib|2.3|2.4|true\n").ToList();

        Assert.Equal(2, list.Count);
        Assert.Equal(("example-tool", "1.0.0"), list[0]);
        Assert.Equal("1.1.0", outdated[0].Available);
        Assert.True(outdated[1].Pinned);
    }

    [Theory]
    [InlineData("example-tool", true)]
    [InlineData("bad id; rm", false)]
    [InlineData("&calc", false)]
    public void Chocolatey_id_validation(string id, bool valid) => Assert.Equal(valid, ChocolateyIds.IsValid(id));

    [Fact]
    public void Scoop_parses_status_table()
    {
        const string output = "Scoop is up to date.\n\nName         Installed Version Latest Version Missing Dependencies Info\n----         ----------------- -------------- -------------------- ----\nexample-cli  1.0.0             1.2.0\nsample-app   3.1               3.2\n";

        var rows = ScoopProvider.ParseTable(output).ToList();

        Assert.Equal(2, rows.Count);
        Assert.Equal(("example-cli", "1.0.0", "1.2.0"), rows[0]);
    }
}
