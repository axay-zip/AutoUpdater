using System.Text.Json;
using System.Text.RegularExpressions;
using AutoUpdater.Core.Orchestration;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Security.Feeds;

/// <summary>A CVE that affects the queried product version, reduced to what the UI needs.</summary>
/// <param name="VersionChecked">
/// True when NVD gives an exact version or a version range that includes ours. False when the only applicable entry
/// says "all versions" (no range): such records cannot confirm the installed version is affected.
/// </param>
public sealed record NvdCve(string Id, double? CvssScore, string? Severity, string Description, string? FixedIn, DateTime? Published, bool VersionChecked = true);

/// <summary>
/// NVD CVE API 2.0 client (https://services.nvd.nist.gov/rest/json/cves/2.0).
/// Queries use virtualMatchString=cpe:2.3:a:VENDOR:PRODUCT:VERSION, so NVD evaluates its affected version ranges.
/// Each returned CVE is re-checked locally: it must list this vendor/product as *vulnerable* for this version
/// (NVD also returns CVEs through unrelated configurations). Results are cached for 24 hours.
/// Privacy: only "vendor:product:version" is sent. Rate limits: ~5 requests / 30 s without an API key.
/// "This product uses data from the NVD API but is not endorsed or certified by the NVD."
/// </summary>
public sealed partial class NvdClient
{
    public const string NoticeText = "This product uses data from the NVD API but is not endorsed or certified by the NVD.";
    private const string Endpoint = "https://services.nvd.nist.gov/rest/json/cves/2.0";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTimeOffset lastRequest = DateTimeOffset.MinValue;

    private readonly FeedCache cache;
    private readonly ILogger<NvdClient> logger;
    private readonly string? apiKey;
    private readonly string cacheDir;

    public NvdClient(FeedCache cache, ILogger<NvdClient> logger)
    {
        this.cache = cache;
        this.logger = logger;
        apiKey = Environment.GetEnvironmentVariable(EnvironmentOverrides.NvdApiKey) is { Length: > 0 } k ? k.Trim() : null;
        cacheDir = Path.Combine(cache.Directory, "nvd");
        Directory.CreateDirectory(cacheDir);
    }

    public bool HasApiKey => apiKey is not null;

    /// <summary>Delay between requests (NVD public rate limits: 5 / 30 s without a key, 50 / 30 s with one).</summary>
    private TimeSpan RequestSpacing => HasApiKey ? TimeSpan.FromMilliseconds(700) : TimeSpan.FromSeconds(6.5);

    public async Task<IReadOnlyList<NvdCve>> GetAffectingAsync(string vendor, string product, string version, CancellationToken cancellationToken)
    {
        var cleanVersion = CleanVersion(version);
        if (cleanVersion is null)
        {
            return [];
        }

        var cacheFile = Path.Combine(cacheDir, SafeFileNameRegex().Replace($"{vendor}_{product}_{cleanVersion}", "_") + ".json");
        string json;
        if (File.Exists(cacheFile) && DateTime.Now - File.GetLastWriteTime(cacheFile) < TimeSpan.FromHours(24))
        {
            json = await File.ReadAllTextAsync(cacheFile, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            json = await FetchAllPagesAsync($"cpe:2.3:a:{vendor}:{product}:{cleanVersion}", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(cacheFile, json, cancellationToken).ConfigureAwait(false);
        }

        return Parse(json, vendor, product, cleanVersion);
    }

    /// <summary>Downloads all pages and stores them as one JSON array of CVE objects.</summary>
    private async Task<string> FetchAllPagesAsync(string matchString, CancellationToken ct)
    {
        var all = new List<JsonElement>();
        var start = 0;
        int total;
        do
        {
            var url = new Uri($"{Endpoint}?virtualMatchString={Uri.EscapeDataString(matchString)}&startIndex={start}&resultsPerPage=2000");
            using var doc = JsonDocument.Parse(await GetWithRateLimitAsync(url, ct).ConfigureAwait(false));
            total = doc.RootElement.TryGetProperty("totalResults", out var t) ? t.GetInt32() : 0;
            if (doc.RootElement.TryGetProperty("vulnerabilities", out var v))
            {
                all.AddRange(v.EnumerateArray().Select(x => x.Clone()));
            }

            start += 2000;
        }
        while (start < total && start < 8000);

        return JsonSerializer.Serialize(new { vulnerabilities = all });
    }

    private async Task<string> GetWithRateLimitAsync(Uri url, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var wait = lastRequest + RequestSpacing - DateTimeOffset.Now;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (apiKey is not null)
                {
                    request.Headers.Add("apiKey", apiKey); // never logged
                }

                lastRequest = DateTimeOffset.Now;
                using var response = await cache.Http.SendAsync(request, ct).ConfigureAwait(false);
                if ((int)response.StatusCode is 403 or 429 or 503 && attempt < 3)
                {
                    logger.LogWarning("NVD rate limit/busy ({Status}); waiting before retry", (int)response.StatusCode);
                    await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Pure parsing + local applicability check (unit-tested with placeholder JSON).</summary>
    public static IReadOnlyList<NvdCve> Parse(string json, string vendor, string product, string version)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("vulnerabilities", out var vulns))
        {
            return [];
        }

        var prefix = $"cpe:2.3:a:{vendor}:{product}:";
        var result = new List<NvdCve>();
        foreach (var item in vulns.EnumerateArray())
        {
            if (!item.TryGetProperty("cve", out var cve) || Str(cve, "id") is not { } id)
            {
                continue;
            }

            if (cve.TryGetProperty("vulnStatus", out var status) && status.GetString() is "Rejected")
            {
                continue;
            }

            var applies = false;
            var versionChecked = false;
            string? fix = null;
            foreach (var match in CpeMatches(cve).Where(m => m.Vulnerable && m.Criteria.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                if (!Applies(match, version))
                {
                    continue;
                }

                applies = true;
                versionChecked |= HasVersionConstraint(match) && SameVersionScheme(match, version);
                var candidate = match.EndExcluding ?? (match.EndIncluding is { } inc ? $"later than {inc}" : null);
                if (candidate is not null && (fix is null || VersionComparer.Compare(candidate, fix) < 0))
                {
                    fix = candidate;
                }
            }

            if (!applies)
            {
                continue;
            }

            var (score, severity) = ReadCvss(cve);
            var description = cve.TryGetProperty("descriptions", out var d)
                ? d.EnumerateArray().Where(x => Str(x, "lang") == "en").Select(x => Str(x, "value")).FirstOrDefault() ?? string.Empty
                : string.Empty;
            DateTime? published = DateTime.TryParse(Str(cve, "published"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var p) ? p : null;
            result.Add(new NvdCve(id, score, severity, description, fix, published, versionChecked));
        }

        return result;
    }

    internal sealed record CpeMatch(bool Vulnerable, string Criteria, string? StartIncluding, string? StartExcluding, string? EndIncluding, string? EndExcluding);

    private static IEnumerable<CpeMatch> CpeMatches(JsonElement cve)
    {
        if (!cve.TryGetProperty("configurations", out var configs))
        {
            yield break;
        }

        foreach (var config in configs.EnumerateArray())
        {
            if (!config.TryGetProperty("nodes", out var nodes))
            {
                continue;
            }

            foreach (var node in nodes.EnumerateArray())
            {
                if (!node.TryGetProperty("cpeMatch", out var matches))
                {
                    continue;
                }

                foreach (var m in matches.EnumerateArray())
                {
                    yield return new CpeMatch(
                        m.TryGetProperty("vulnerable", out var v) && v.GetBoolean(),
                        Str(m, "criteria") ?? string.Empty,
                        Str(m, "versionStartIncluding"),
                        Str(m, "versionStartExcluding"),
                        Str(m, "versionEndIncluding"),
                        Str(m, "versionEndExcluding"));
                }
            }
        }
    }

    /// <summary>
    /// False when the NVD bounds use dates ("2019-08-07") but the installed version is dotted ("2.10.91.91"), or the
    /// other way round. Comparing different numbering schemes gives meaningless results (seen with Steam).
    /// </summary>
    internal static bool SameVersionScheme(CpeMatch m, string version)
    {
        var bounds = new[] { m.StartIncluding, m.StartExcluding, m.EndIncluding, m.EndExcluding }.OfType<string>().ToList();
        return bounds.All(b => DateVersionRegex().IsMatch(b) == DateVersionRegex().IsMatch(version));
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}")]
    private static partial Regex DateVersionRegex();

    /// <summary>An explicit version in the CPE or any start/end bound.</summary>
    internal static bool HasVersionConstraint(CpeMatch m)
    {
        var parts = m.Criteria.Split(':');
        var cpeVersion = parts.Length > 5 ? parts[5] : "*";
        return cpeVersion is not "*" and not "-" || m.StartIncluding is not null || m.StartExcluding is not null || m.EndIncluding is not null || m.EndExcluding is not null;
    }

    /// <summary>True when the installed version falls inside the CPE match (exact version or version range).</summary>
    internal static bool Applies(CpeMatch m, string version)
    {
        var parts = m.Criteria.Split(':');
        var cpeVersion = parts.Length > 5 ? parts[5] : "*";
        if (cpeVersion is not "*" and not "-")
        {
            return VersionComparer.Compare(cpeVersion.Replace("\\", string.Empty, StringComparison.Ordinal), version) == 0;
        }

        if (m.StartIncluding is { } si && VersionComparer.Compare(version, si) < 0)
        {
            return false;
        }

        if (m.StartExcluding is { } se && VersionComparer.Compare(version, se) <= 0)
        {
            return false;
        }

        if (m.EndExcluding is { } ee && VersionComparer.Compare(version, ee) >= 0)
        {
            return false;
        }

        if (m.EndIncluding is { } ei && VersionComparer.Compare(version, ei) > 0)
        {
            return false;
        }

        return true;
    }

    private static (double? Score, string? Severity) ReadCvss(JsonElement cve)
    {
        if (!cve.TryGetProperty("metrics", out var metrics))
        {
            return (null, null);
        }

        foreach (var key in new[] { "cvssMetricV40", "cvssMetricV31", "cvssMetricV30", "cvssMetricV2" })
        {
            if (!metrics.TryGetProperty(key, out var list) || list.GetArrayLength() == 0)
            {
                continue;
            }

            var metric = list.EnumerateArray().FirstOrDefault(x => Str(x, "type") == "Primary");
            if (metric.ValueKind == JsonValueKind.Undefined)
            {
                metric = list[0];
            }

            var data = metric.GetProperty("cvssData");
            double? score = data.TryGetProperty("baseScore", out var s) ? s.GetDouble() : null;
            var severity = Str(data, "baseSeverity") ?? Str(metric, "baseSeverity");
            return (score, severity);
        }

        return (null, null);
    }

    /// <summary>"24.07 (x64)" → "24.07"; "131.0.6778.86" stays; rejects empty/unknown values.</summary>
    public static string? CleanVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var m = VersionTokenRegex().Match(version);
        return m.Success ? m.Value : null;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    [GeneratedRegex(@"\d+(\.\d+)*([a-z]\d*)?", RegexOptions.IgnoreCase)]
    private static partial Regex VersionTokenRegex();

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex SafeFileNameRegex();
}
