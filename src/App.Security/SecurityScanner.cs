using System.Security.Cryptography.X509Certificates;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using AutoUpdater.Security.Checks;
using AutoUpdater.Security.Feeds;
using AutoUpdater.Security.Interop;
using AutoUpdater.Security.Matching;
using AutoUpdater.Security.Pqc;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Security;

/// <summary>
/// Runs the security check: downloads/refreshes public data (CISA KEV, LOLDrivers), looks up mapped apps in NVD,
/// evaluates Windows/driver/CPU state and PQC readiness, then marks findings whose program is running.
/// Read-only and best-effort: a failing source is reported in <see cref="SecurityReport.Sources"/>, never thrown.
/// </summary>
public sealed class SecurityScanner(
    FeedCache feeds,
    NvdClient nvd,
    ISettingsStore settings,
    ILogger<SecurityScanner> logger) : ISecurityScanner
{
    public async Task<SecurityReport> ScanAsync(SecurityScanInput input, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var sources = new List<SecuritySourceStatus>();
        var findings = new List<SecurityFinding>();
        var dataDir = Path.Combine(AppContext.BaseDirectory, "Data");

        // 1. CISA KEV
        progress?.Report("Downloading CISA Known Exploited Vulnerabilities…");
        var kev = KevCatalog.Empty;
        var (kevPath, kevUpdated, kevError) = await feeds.GetAsync("kev.json", KevCatalog.FeedUrl, TimeSpan.FromHours(12), cancellationToken).ConfigureAwait(false);
        if (kevPath is not null)
        {
            kev = KevCatalog.Parse(await File.ReadAllTextAsync(kevPath, cancellationToken).ConfigureAwait(false));
        }

        sources.Add(new SecuritySourceStatus("CISA KEV", kevUpdated, kev.Entries.Count, kevError));

        // 2. Apps: NVD (exact version) for mapped apps, KEV name match for the rest
        var map = CpeMap.Load(Path.Combine(dataDir, "cpe-map.json"));
        var nvdErrors = 0;
        var nvdQueried = 0;
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var app in input.Software.Where(s => s.Eligibility != UpdateEligibility.Excluded))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = map.Find(app.Name, app.Publisher);
            var version = NvdClient.CleanVersion(app.CurrentVersion);
            if (entry is null || version is null)
            {
                if (KevNameMatch(app, kev) is { } possible)
                {
                    findings.Add(possible);
                }

                continue;
            }

            var key = $"{entry.Vendor}:{entry.Product}:{version}";
            if (!mapped.Add(key) || !settings.Current.EnableNvdLookups)
            {
                continue;
            }

            try
            {
                progress?.Report($"Checking {app.Name} {version} in NVD…");
                var cves = await nvd.GetAffectingAsync(entry.Vendor, entry.Product, version, cancellationToken).ConfigureAwait(false);
                nvdQueried++;
                if (SoftwareVulnerabilityMatcher.FromNvd(app, entry, version, cves, kev) is { } finding)
                {
                    findings.Add(finding);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or IOException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                nvdErrors++;
                logger.LogWarning(ex, "NVD lookup failed for {Product}", key);
            }
        }

        sources.Add(new SecuritySourceStatus(
            nvd.HasApiKey ? "NVD (API key)" : "NVD",
            settings.Current.EnableNvdLookups ? DateTimeOffset.Now : null,
            nvdQueried,
            !settings.Current.EnableNvdLookups ? "Online NVD lookups are turned off in Settings." : nvdErrors > 0 ? $"{nvdErrors} lookup(s) failed (offline or rate-limited); results may be incomplete." : null));

        // 3. Windows: pending security updates, lifecycle, blocklist, memory integrity, CPU
        progress?.Report("Checking Windows security state…");
        findings.AddRange(SystemChecks.PendingSecurityUpdates(input.WindowsUpdate, kev));
        var lifecycleFile = Path.Combine(dataDir, "windows-lifecycle.json");
        if (File.Exists(lifecycleFile) && SystemChecks.OsLifecycle(input.Inventory, await File.ReadAllTextAsync(lifecycleFile, cancellationToken).ConfigureAwait(false), DateTime.Today) is { } os)
        {
            findings.Add(os);
        }

        var blocklist = LocalCollectors.DriverBlocklistSetting();
        if (SystemChecks.DriverBlocklist(blocklist) is { } bl)
        {
            findings.Add(bl);
        }

        if (SystemChecks.MemoryIntegrity(LocalCollectors.HvciRunning()) is { } hvci)
        {
            findings.Add(hvci);
        }

        findings.AddRange(SystemChecks.CpuMitigations(
            SecurityNative.QueryFlags(SecurityNative.SystemSpeculationControlInformation),
            SecurityNative.QueryFlags(SecurityNative.SystemKernelVaShadowInformation),
            input.Inventory?.Cpus.FirstOrDefault()?.Name));

        // 4. Drivers: LOLDrivers hash match
        progress?.Report("Checking drivers against LOLDrivers…");
        var (lolPath, lolUpdated, lolError) = await feeds.GetAsync("loldrivers.json", LolDriversCatalog.FeedUrl, TimeSpan.FromDays(3), cancellationToken).ConfigureAwait(false);
        var lol = LolDriversCatalog.Empty;
        if (lolPath is not null)
        {
            await using var stream = File.OpenRead(lolPath);
            lol = LolDriversCatalog.Parse(stream);
        }

        sources.Add(new SecuritySourceStatus("LOLDrivers", lolUpdated, lol.DriverCount, lolError));
        if (lol.SampleCount > 0)
        {
            var drivers = await Task.Run(LocalCollectors.InstalledDrivers, cancellationToken).ConfigureAwait(false);
            findings.AddRange(await Task.Run(() => LocalCollectors.VulnerableDrivers(drivers, lol, blocklist != 0).ToList(), cancellationToken).ConfigureAwait(false));
        }

        // 5. Running programs
        var running = LocalCollectors.RunningPrograms();
        findings = findings.Select(f => f.Category == FindingCategory.Application && LocalCollectors.IsRunning(f, running) ? f with { IsRunning = true } : f).ToList();

        // 6. PQC readiness
        progress?.Report("Checking post-quantum readiness…");
        var pqc = await Task.Run(() => PqcChecks(input, cancellationToken), cancellationToken).ConfigureAwait(false);

        var ordered = findings
            .OrderByDescending(f => f.KnownExploited)
            .ThenByDescending(f => f.Severity)
            .ThenByDescending(f => f.IsRunning)
            .ThenBy(f => f.Confidence)
            .ThenBy(f => f.AffectedName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        logger.LogInformation("Security check: {Findings} findings ({Exploited} exploited), PQC checks {Checks}", ordered.Count, ordered.Count(f => f.KnownExploited), pqc.Count);
        return new SecurityReport { Findings = ordered, PqcChecks = pqc, Sources = sources, CompletedAt = DateTimeOffset.Now };
    }

    private static SecurityFinding? KevNameMatch(SoftwareItem app, KevCatalog kev) => SoftwareVulnerabilityMatcher.FromKevByName(app, kev);

    private static List<PqcCheck> PqcChecks(SecurityScanInput input, CancellationToken ct)
    {
        var checks = new List<PqcCheck>
        {
            PqcRules.CngAlgorithm("ML-KEM", SecurityNative.ProbeCngAlgorithm("ML-KEM"), optional: false),
            PqcRules.CngAlgorithm("ML-DSA", SecurityNative.ProbeCngAlgorithm("ML-DSA"), optional: false),
            PqcRules.CngAlgorithm("SLH-DSA", SecurityNative.ProbeCngAlgorithm("SLH-DSA"), optional: true),
        };
        checks.AddRange(PqcRules.BrowserChecks(input.Software));

        var windowsSsh = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe");
        if (PqcRules.SshCheck("net-ssh-windows", "Windows OpenSSH client", PqcCollectors.SshVersion(windowsSsh), windowsSsh) is { } ssh)
        {
            checks.Add(ssh);
        }

        var gitSsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "usr", "bin", "ssh.exe");
        if (PqcRules.SshCheck("net-ssh-git", "Git for Windows SSH", PqcCollectors.SshVersion(gitSsh), gitSsh) is { } git)
        {
            checks.Add(git);
        }

        checks.Add(PqcRules.OpenSslCheck(PqcCollectors.OpenSslLibraries(ct)));
        checks.Add(PqcRules.DotNetCheck(PqcCollectors.DotNetRuntimes()));
        checks.Add(PqcRules.JavaCheck(PqcCollectors.JavaVersions(input.Software)));

        var personal = PqcCollectors.Certificates(StoreName.My, StoreLocation.CurrentUser)
            .Concat(PqcCollectors.Certificates(StoreName.My, StoreLocation.LocalMachine)).ToList();
        checks.Add(PqcRules.PersonalCertificates(personal));
        checks.Add(PqcRules.RootCertificates(PqcCollectors.Certificates(StoreName.Root, StoreLocation.LocalMachine)));
        checks.Add(PqcRules.Tpm(PqcCollectors.TpmVersion()));
        return checks;
    }
}
