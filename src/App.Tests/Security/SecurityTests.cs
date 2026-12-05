using System.Text;
using AutoUpdater.Core.Models;
using AutoUpdater.Security.Checks;
using AutoUpdater.Security.Feeds;
using AutoUpdater.Security.Matching;
using AutoUpdater.Security.Pqc;

namespace AutoUpdater.Tests.Security;

/// <summary>Security checks with placeholder vendors, products and CVE ids only.</summary>
public class FeedParsingTests
{
    private const string KevJson = """
        { "catalogVersion": "2099.01.01", "vulnerabilities": [
          { "cveID": "CVE-2099-0001", "vendorProject": "Example Corp", "product": "Example Tool", "vulnerabilityName": "Example Tool RCE", "dateAdded": "2099-01-01", "knownRansomwareCampaignUse": "Known" },
          { "cveID": "CVE-2099-0002", "vendorProject": "Other Vendor", "product": "Windows", "vulnerabilityName": "Generic", "dateAdded": "2099-01-02", "knownRansomwareCampaignUse": "Unknown" }
        ] }
        """;

    // Placeholder NVD response: one CVE in range, one through an unrelated product only, one outside the range, one platform-only.
    private const string NvdJson = """
        { "vulnerabilities": [
          { "cve": { "id": "CVE-2099-1000", "published": "2099-01-01T00:00:00", "descriptions": [{ "lang": "en", "value": "Example issue." }],
            "metrics": { "cvssMetricV31": [{ "type": "Primary", "cvssData": { "baseScore": 7.8, "baseSeverity": "HIGH" } }] },
            "configurations": [
              { "nodes": [{ "cpeMatch": [{ "vulnerable": true, "criteria": "cpe:2.3:a:othervendor:otherproduct:-:*:*:*:*:*:*:*" }] }] },
              { "nodes": [{ "cpeMatch": [{ "vulnerable": true, "criteria": "cpe:2.3:a:example:tool:*:*:*:*:*:*:*:*", "versionEndExcluding": "24.09" }] }] } ] } },
          { "cve": { "id": "CVE-2099-1001", "configurations": [
              { "nodes": [{ "cpeMatch": [{ "vulnerable": true, "criteria": "cpe:2.3:a:othervendor:otherproduct:*:*:*:*:*:*:*:*" }] }] } ] } },
          { "cve": { "id": "CVE-2099-1002", "configurations": [
              { "nodes": [{ "cpeMatch": [{ "vulnerable": true, "criteria": "cpe:2.3:a:example:tool:*:*:*:*:*:*:*:*", "versionEndExcluding": "20.00" }] }] } ] } },
          { "cve": { "id": "CVE-2099-1003", "configurations": [
              { "nodes": [{ "cpeMatch": [{ "vulnerable": false, "criteria": "cpe:2.3:a:example:tool:*:*:*:*:*:*:*:*" }] }] } ] } }
        ] }
        """;

    [Fact]
    public void Kev_is_parsed_with_ransomware_flag()
    {
        var kev = KevCatalog.Parse(KevJson);

        Assert.Equal(2, kev.Entries.Count);
        Assert.Equal("2099.01.01", kev.CatalogVersion);
        Assert.True(kev.TryGet("cve-2099-0001", out var e));
        Assert.True(e.KnownRansomwareUse);
    }

    [Fact]
    public void Nvd_keeps_only_cves_that_affect_this_product_version()
    {
        var cves = NvdClient.Parse(NvdJson, "example", "tool", "24.07");

        var cve = Assert.Single(cves);
        Assert.Equal("CVE-2099-1000", cve.Id);
        Assert.Equal("24.09", cve.FixedIn);
        Assert.Equal(7.8, cve.CvssScore);
        Assert.Equal("HIGH", cve.Severity);
    }

    [Fact]
    public void Nvd_version_at_or_after_fix_is_not_affected() =>
        Assert.Empty(NvdClient.Parse(NvdJson, "example", "tool", "24.09"));

    [Theory]
    [InlineData("24.07 (x64)", "24.07")]
    [InlineData("131.0.6778.86", "131.0.6778.86")]
    [InlineData("v2.3.1-beta", "2.3.1")]
    [InlineData("", null)]
    [InlineData("unknown", null)]
    public void Versions_are_cleaned_for_cpe_queries(string input, string? expected) => Assert.Equal(expected, NvdClient.CleanVersion(input));

    [Fact]
    public void LolDrivers_tolerates_duplicate_case_keys_and_matches_hashes()
    {
        var sha = new string('a', 64);
        var json = $$"""
            [ { "Id": "drv-1", "Category": "vulnerable driver", "Tags": ["example.sys"], "Commands": { "init": 1, "INIT": 2 },
                "KnownVulnerableSamples": [ { "Filename": "example.sys", "SHA256": "{{sha.ToUpperInvariant()}}" } ] },
              { "Id": "drv-2", "Category": "malicious", "KnownVulnerableSamples": [ { "SHA256": "short" } ] } ]
            """;
        var catalog = LolDriversCatalog.Parse(new MemoryStream(Encoding.UTF8.GetBytes(json)));

        Assert.Equal(2, catalog.DriverCount);
        Assert.Equal(1, catalog.SampleCount);
        Assert.True(catalog.TryMatch(sha, out var hit));
        Assert.Equal("example.sys", hit.Name);
    }
}

public class MatchingTests
{
    private const string MapJson = """
        { "entries": [
          { "vendor": "example", "product": "browser_esr", "names": ["example browser esr"] },
          { "vendor": "example", "product": "browser", "names": ["example browser"], "exclude": ["esr", "helper"] },
          { "vendor": "example", "product": "vcs", "names": ["vcs"], "publisher": "example community" }
        ] }
        """;

    private static SoftwareItem App(string name, string? publisher = "Example Corp", string version = "1.0", bool update = false) => new()
    {
        Id = name, Name = name, Publisher = publisher, CurrentVersion = version, AvailableVersion = update ? "2.0" : null,
        Source = SoftwareSource.WinGet, ProviderName = "WinGet", UpdateMethod = UpdateMethod.WinGet,
        Eligibility = update ? UpdateEligibility.UpdateAvailable : UpdateEligibility.UpToDate,
    };

    [Fact]
    public void Cpe_map_respects_order_exclusions_and_publisher()
    {
        var map = CpeMap.Parse(MapJson);

        Assert.Equal("browser_esr", map.Find("Example Browser ESR 115", "Example")?.Product);
        Assert.Equal("browser", map.Find("Example Browser", "Example")?.Product);
        Assert.Null(map.Find("Example Browser Update Helper", "Example"));
        Assert.Null(map.Find("VCS Desktop", "Someone Else"));
        Assert.Equal("vcs", map.Find("VCS", "The Example Community")?.Product);
    }

    [Fact]
    public void Exact_entries_do_not_match_longer_product_names()
    {
        var map = CpeMap.Parse("""{ "entries": [ { "vendor": "example", "product": "edge", "names": ["example edge"], "exact": true } ] }""");

        Assert.NotNull(map.Find("Example Edge", null));
        Assert.NotNull(map.Find("Example Edge 131.0.2", null));
        Assert.NotNull(map.Find("Example Edge (x64)", null));
        Assert.Null(map.Find("Example Edge For Game Bar", null));
        Assert.Null(map.Find("Example Edge WebView2 Runtime", null));
    }

    [Fact]
    public void All_versions_nvd_records_are_only_a_possible_match()
    {
        var map = new CpeMapEntry("example", "tool", ["example tool"], null, null);
        var unbounded = new List<NvdCve> { new("CVE-2099-7", 9.8, "CRITICAL", "desc", null, null, VersionChecked: false) };
        var mixed = new List<NvdCve> { new("CVE-2099-7", 9.8, "CRITICAL", "desc", null, null, VersionChecked: false), new("CVE-2099-8", 5.0, "MEDIUM", "desc", "2.0", null) };

        var possible = SoftwareVulnerabilityMatcher.FromNvd(App("Example Tool"), map, "1.0", unbounded, KevCatalog.Empty)!;
        var confirmed = SoftwareVulnerabilityMatcher.FromNvd(App("Example Tool"), map, "1.0", mixed, KevCatalog.Empty)!;

        Assert.Equal(MatchConfidence.Possible, possible.Confidence);
        Assert.Equal(FindingSeverity.Medium, possible.Severity); // capped: not confirmed
        Assert.Equal(MatchConfidence.Confirmed, confirmed.Confidence);
        Assert.Equal(FindingSeverity.Medium, confirmed.Severity); // based on the confirmed CVE only
        Assert.Contains("1 more without version details", confirmed.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Nvd_marks_all_versions_records()
    {
        const string json = """
            { "vulnerabilities": [ { "cve": { "id": "CVE-2099-9", "configurations": [
              { "nodes": [{ "cpeMatch": [{ "vulnerable": true, "criteria": "cpe:2.3:a:example:tool:*:*:*:*:*:*:*:*" }] }] } ] } } ] }
            """;
        Assert.False(Assert.Single(NvdClient.Parse(json, "example", "tool", "1.0")).VersionChecked);
    }

    [Fact]
    public void Exploited_cve_raises_severity_and_update_key_is_set_only_when_updatable()
    {
        var kev = KevCatalog.Parse("""{ "vulnerabilities": [ { "cveID": "CVE-2099-1", "vendorProject": "Example", "product": "Tool" } ] }""");
        var cves = new List<NvdCve> { new("CVE-2099-1", 5.0, "MEDIUM", "desc", "1.5", null), new("CVE-2099-2", 4.0, "MEDIUM", "desc", "1.8", null) };
        var map = new CpeMapEntry("example", "tool", ["example tool"], null, null);

        var withUpdate = SoftwareVulnerabilityMatcher.FromNvd(App("Example Tool", update: true), map, "1.0", cves, kev)!;
        var noUpdate = SoftwareVulnerabilityMatcher.FromNvd(App("Example Tool"), map, "1.0", cves, kev)!;

        Assert.True(withUpdate.KnownExploited);
        Assert.Equal(FindingSeverity.High, withUpdate.Severity);
        Assert.Equal("1.8", withUpdate.FixedVersion);
        Assert.Equal(MatchConfidence.Confirmed, withUpdate.Confidence);
        Assert.NotNull(withUpdate.SoftwareKey);
        Assert.Null(noUpdate.SoftwareKey);
    }

    [Fact]
    public void Kev_name_match_is_strict()
    {
        var kev = KevCatalog.Parse("""
            { "vulnerabilities": [
              { "cveID": "CVE-2099-10", "vendorProject": "Example Corp", "product": "Example Tool" },
              { "cveID": "CVE-2099-11", "vendorProject": "Example Corp", "product": "Server" },
              { "cveID": "CVE-2099-12", "vendorProject": "Microsoft", "product": "Example Tool" } ] }
            """);

        var hit = SoftwareVulnerabilityMatcher.FromKevByName(App("Example Tool Pro", "Example Corp Inc."), kev);
        Assert.NotNull(hit);
        Assert.Equal(MatchConfidence.Possible, hit.Confidence);
        Assert.Equal(["CVE-2099-10"], hit.CveIds);

        Assert.Null(SoftwareVulnerabilityMatcher.FromKevByName(App("Example Tool Pro", "Different Publisher"), kev));
        Assert.Null(SoftwareVulnerabilityMatcher.FromKevByName(App("Example Server Edition", "Example Corp"), kev)); // generic product word
        Assert.Null(SoftwareVulnerabilityMatcher.FromKevByName(App("Example Tool", "Microsoft Corporation"), kev)); // covered by Windows Update
    }
}

public class SystemCheckTests
{
    [Fact]
    public void Pending_security_updates_are_reported_and_escalated_when_exploited()
    {
        var kev = KevCatalog.Parse("""{ "vulnerabilities": [ { "cveID": "CVE-2099-5", "vendorProject": "Example", "product": "OS" } ] }""");
        var status = new WindowsUpdateStatus
        {
            PendingDetails =
            [
                new("Example cumulative update", "Moderate", ["CVE-2099-5"], ["KB0000001"]),
                new("Example driver update", null, [], []),
            ],
        };

        var finding = Assert.Single(SystemChecks.PendingSecurityUpdates(status, kev));
        Assert.True(finding.KnownExploited);
        Assert.Equal(FindingSeverity.High, finding.Severity);
    }

    [Fact]
    public void Lifecycle_reports_ended_and_ignores_unknown_builds()
    {
        const string json = """{ "builds": [ { "build": 11111, "name": "Example Windows", "homePro": "2099-01-01", "enterprise": "2100-01-01" } ] }""";
        HardwareInventory Inv(string build, string caption) => new()
        {
            Os = new OsInfo(caption, "10.0", build, "x64", "X"), Cpus = [], Memory = new MemoryInfo(0, null, 0), Gpus = [], Disks = [],
            Board = new BoardInfo(null, null, null), Bios = new BiosInfo(null, null, null, null), Security = new SecurityInfo(null, null),
        };

        var ended = SystemChecks.OsLifecycle(Inv("11111", "Windows Pro"), json, new DateTime(2099, 6, 1));
        Assert.Equal(FindingSeverity.High, ended!.Severity);
        Assert.Null(SystemChecks.OsLifecycle(Inv("11111", "Windows Enterprise"), json, new DateTime(2099, 6, 1))); // enterprise date far away
        Assert.Null(SystemChecks.OsLifecycle(Inv("99999", "Windows Pro"), json, new DateTime(2099, 6, 1)));
    }

    [Theory]
    [InlineData(0x7C86F3D9u, 0x2020u, 0)] // mitigation on, KVA not required
    [InlineData(0x00000004u, 0x2020u, 1)] // Spectre v2 off: no hardware support
    [InlineData(0x00000001u, 0x0030u, 1)] // Meltdown required but not enabled
    public void Cpu_mitigation_flags(uint spec, uint kva, int expected) =>
        Assert.Equal(expected, SystemChecks.CpuMitigations(spec, kva, "Example CPU").Count());

    [Fact]
    public void Driver_blocklist_and_memory_integrity()
    {
        Assert.NotNull(SystemChecks.DriverBlocklist(0));
        Assert.Null(SystemChecks.DriverBlocklist(1));
        Assert.Null(SystemChecks.DriverBlocklist(null));
        Assert.NotNull(SystemChecks.MemoryIntegrity(false));
        Assert.Null(SystemChecks.MemoryIntegrity(true));
    }

    [Fact]
    public void Vulnerable_driver_is_matched_by_hash()
    {
        var sha = new string('b', 64);
        var catalog = LolDriversCatalog.Parse(new MemoryStream(Encoding.UTF8.GetBytes($$"""[ { "Id": "d1", "Category": "vulnerable driver", "KnownVulnerableSamples": [ { "Filename": "x.sys", "SHA256": "{{sha}}" } ] } ]""")));
        var drivers = new List<InstalledDriverFile> { new("x", "Example Driver", @"C:\Example\x.sys", true), new("y", "Other", @"C:\Example\y.sys", false) };

        var finding = Assert.Single(LocalCollectors.VulnerableDrivers(drivers, catalog, blocklistOn: true, hash: p => p.EndsWith("x.sys", StringComparison.Ordinal) ? sha : new string('c', 64)));
        Assert.Equal(FindingSeverity.High, finding.Severity);
        Assert.True(finding.IsRunning);
    }

    [Theory]
    [InlineData(@"\??\C:\Example\drv.sys", @"C:\Example\drv.sys")]
    [InlineData(@"C:\Example\drv.sys", @"C:\Example\drv.sys")]
    [InlineData("", null)]
    public void Driver_paths_are_normalized(string raw, string? expected) => Assert.Equal(expected, LocalCollectors.NormalizeDriverPath(raw));
}

public class PqcTests
{
    private static SoftwareItem App(string name, string version) => new() { Id = name, Name = name, CurrentVersion = version, Source = SoftwareSource.WinGet, ProviderName = "WinGet" };

    [Fact]
    public void Cng_probe_statuses()
    {
        Assert.Equal(PqcStatus.Ready, PqcRules.CngAlgorithm("ML-KEM", 0, optional: false).Status);
        Assert.Equal(PqcStatus.NotReady, PqcRules.CngAlgorithm("ML-KEM", unchecked((int)0xC0000225), optional: false).Status);
        Assert.Equal(PqcStatus.Informational, PqcRules.CngAlgorithm("SLH-DSA", unchecked((int)0xC0000225), optional: true).Status);
    }

    [Fact]
    public void Browser_thresholds()
    {
        var checks = PqcRules.BrowserChecks([App("Google Chrome", "131.0.1"), App("Mozilla Firefox (x64 en-US)", "115.0"), App("Microsoft Edge WebView2 Runtime", "99.0")]).ToList();

        Assert.Equal(2, checks.Count);
        Assert.Equal(PqcStatus.Ready, checks.Single(c => c.Title.Contains("Chrome", StringComparison.Ordinal)).Status);
        Assert.Equal(PqcStatus.NotReady, checks.Single(c => c.Title.Contains("Firefox", StringComparison.Ordinal)).Status);
    }

    [Theory]
    [InlineData("OpenSSH_for_Windows_9.5p2, LibreSSL 3.8.2", PqcStatus.Partial)]
    [InlineData("OpenSSH_10.0p2, OpenSSL 3.5.0", PqcStatus.Ready)]
    [InlineData("OpenSSH_8.1p1, LibreSSL 2.9.2", PqcStatus.NotReady)]
    public void Ssh_versions(string output, PqcStatus expected) =>
        Assert.Equal(expected, PqcRules.SshCheck("id", "Example SSH", output, "ssh.exe")!.Status);

    [Fact]
    public void Ssh_unparseable_output_is_skipped() => Assert.Null(PqcRules.SshCheck("id", "x", "not ssh", "ssh.exe"));

    [Fact]
    public void OpenSsl_statuses()
    {
        Assert.Equal(PqcStatus.NotApplicable, PqcRules.OpenSslCheck([]).Status);
        Assert.Equal(PqcStatus.Ready, PqcRules.OpenSslCheck([("a", "3.5.1")]).Status);
        Assert.Equal(PqcStatus.Partial, PqcRules.OpenSslCheck([("a", "3.5.1"), ("b", "3.0.13")]).Status);
        var old = PqcRules.OpenSslCheck([("b", "1.1.1w")]);
        Assert.Equal(PqcStatus.NotReady, old.Status);
        Assert.Contains("1.x", old.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Runtimes()
    {
        Assert.Equal(PqcStatus.Ready, PqcRules.DotNetCheck(["8.0.10", "10.0.1"]).Status);
        Assert.Equal(PqcStatus.NotReady, PqcRules.DotNetCheck(["8.0.10"]).Status);
        Assert.Equal(PqcStatus.NotApplicable, PqcRules.JavaCheck([]).Status);
        Assert.Equal(PqcStatus.Ready, PqcRules.JavaCheck(["24.0.1"]).Status);
        Assert.Equal(PqcStatus.NotReady, PqcRules.JavaCheck(["1.8.0_401", "17.0.2"]).Status);
    }

    [Fact]
    public void Certificates_classification()
    {
        var strong = new CertificateInfo("My", "CN=Example", "RSA", 3072, "sha256RSA", new DateTime(2099, 1, 1));
        var weak = strong with { KeySize = 1024 };
        var sha1 = strong with { SignatureAlgorithm = "sha1RSA" };
        var pqc = strong with { KeyAlgorithm = "ML-DSA", KeySize = 0, SignatureAlgorithm = "ML-DSA-65" };

        Assert.Equal(PqcStatus.Partial, PqcRules.PersonalCertificates([strong]).Status);
        Assert.Equal(PqcStatus.NotReady, PqcRules.PersonalCertificates([strong, weak]).Status);
        Assert.True(PqcRules.IsWeak(sha1));
        Assert.Equal(PqcStatus.Ready, PqcRules.PersonalCertificates([pqc]).Status);
        Assert.Equal(PqcStatus.NotApplicable, PqcRules.PersonalCertificates([]).Status);
    }

    [Fact]
    public void Score_ignores_informational_checks()
    {
        PqcCheck C(PqcStatus s) => new() { Id = s.ToString(), Area = "a", Title = "t", Status = s, Detail = "d" };
        var report = new SecurityReport { PqcChecks = [C(PqcStatus.Ready), C(PqcStatus.Partial), C(PqcStatus.NotReady), C(PqcStatus.Informational), C(PqcStatus.NotApplicable)] };

        Assert.Equal(50, report.PqcScore);
    }
}

public class VersionSchemeTests
{
    [Fact]
    public void Date_based_nvd_ranges_do_not_confirm_dotted_versions()
    {
        const string json = """
            { "vulnerabilities": [ { "cve": { "id": "CVE-2099-20", "configurations": [
              { "nodes": [{ "cpeMatch": [{ "vulnerable": true, "criteria": "cpe:2.3:a:example:client:*:*:*:*:*:*:*:*", "versionEndIncluding": "2099-08-07" }] }] } ] } } ] }
            """;
        var cve = Assert.Single(NvdClient.Parse(json, "example", "client", "2.10.91.91"));
        Assert.False(cve.VersionChecked);
    }
}

public class ShippedCpeMapTests
{
    private static readonly CpeMap Map = CpeMap.Load(Path.Combine(AppContext.BaseDirectory, "Data", "cpe-map.json"));

    [Theory]
    [InlineData("Notepad++ (64-bit x64)", "Notepad++ Team", "notepad\\+\\+")]
    [InlineData("KeePass Password Safe 2.57", "Dominik Reichl", "keepass")]
    [InlineData("Google Chrome", "Google LLC", "chrome")]
    [InlineData("Microsoft Edge", "Microsoft Corporation", "edge_chromium")]
    public void Shipped_map_matches_known_apps(string name, string publisher, string product) =>
        Assert.Equal(product, Map.Find(name, publisher)?.Product);

    [Theory]
    [InlineData("Microsoft Edge For Game Bar", "Microsoft Corporation")]
    [InlineData("Microsoft Edge WebView2 Runtime", "Microsoft Corporation")]
    [InlineData("Steam", "Valve Corporation")]
    [InlineData("GitHub Desktop", "GitHub, Inc.")]
    public void Shipped_map_rejects_lookalikes(string name, string publisher) => Assert.Null(Map.Find(name, publisher));
}
