using System.Globalization;
using System.Text.RegularExpressions;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Orchestration;

namespace AutoUpdater.Security.Pqc;

/// <summary>A certificate reduced to what PQC readiness needs.</summary>
public sealed record CertificateInfo(string Store, string Subject, string KeyAlgorithm, int KeySize, string SignatureAlgorithm, DateTime NotAfter);

/// <summary>
/// Pure post-quantum readiness rules (unit-tested). Version thresholds come from vendor release notes — VERIFY when updating:
///  * Chrome / Edge 131+: hybrid X25519 + ML-KEM-768 TLS key exchange on by default.
///  * Firefox 132+: hybrid ML-KEM TLS key exchange on by default (desktop).
///  * OpenSSH 9.0+: sntrup761x25519 hybrid default; 10.0+: mlkem768x25519 default.
///  * OpenSSL 3.5+: ML-KEM, ML-DSA, SLH-DSA built in.
///  * .NET 10+: MLKem / MLDsa APIs.   * Java 24+: ML-KEM (JEP 496) / ML-DSA (JEP 497).
/// </summary>
public static partial class PqcRules
{
    public const string AreaOs = "Operating system";
    public const string AreaNetwork = "Network software";
    public const string AreaRuntimes = "Developer runtimes";
    public const string AreaKeys = "Keys & certificates";
    public const string AreaHardware = "Hardware";

    private static readonly (string Match, string Label, int ReadyMajor)[] Browsers =
    [
        ("google chrome", "Google Chrome", 131),
        ("microsoft edge", "Microsoft Edge", 131),
        ("mozilla firefox", "Mozilla Firefox", 132),
    ];

    public static PqcCheck CngAlgorithm(string algorithm, int ntStatus, bool optional) => new()
    {
        Id = $"os-cng-{algorithm.ToLowerInvariant()}",
        Area = AreaOs,
        Title = $"Windows crypto supports {algorithm}",
        Status = ntStatus == 0 ? PqcStatus.Ready : optional ? PqcStatus.Informational : PqcStatus.NotReady,
        Detail = ntStatus == 0
            ? $"Windows Cryptography API: Next Generation (CNG) provides {algorithm}, so Windows and apps that use it can do post-quantum {(algorithm.Contains("KEM", StringComparison.Ordinal) ? "key exchange" : "signatures")}."
            : $"{algorithm} is not available in this Windows build (CNG status 0x{ntStatus:X8}).",
        Recommendation = ntStatus == 0 ? null : optional ? "Optional algorithm; no action needed." : "Install the latest Windows version through Windows Update.",
        Evidence = [$"BCryptOpenAlgorithmProvider(\"{algorithm}\") → 0x{ntStatus:X8}"],
    };

    /// <summary>One check per installed browser with a known threshold; other Chromium browsers are informational.</summary>
    public static IEnumerable<PqcCheck> BrowserChecks(IEnumerable<SoftwareItem> software)
    {
        foreach (var (match, label, ready) in Browsers)
        {
            var app = software.FirstOrDefault(s => s.Name.Contains(match, StringComparison.OrdinalIgnoreCase)
                                                   && !s.Name.Contains("webview", StringComparison.OrdinalIgnoreCase)
                                                   && !s.Name.Contains("update", StringComparison.OrdinalIgnoreCase));
            if (app?.CurrentVersion is not { } version)
            {
                continue;
            }

            var major = Major(version);
            yield return new PqcCheck
            {
                Id = $"net-browser-{label.Replace(' ', '-').ToLowerInvariant()}",
                Area = AreaNetwork,
                Title = $"{label} uses post-quantum TLS",
                Status = major >= ready ? PqcStatus.Ready : PqcStatus.NotReady,
                Detail = major >= ready
                    ? $"{label} {version} negotiates hybrid ML-KEM key exchange with websites that support it (on by default since version {ready})."
                    : $"{label} {version} is older than version {ready}, the first with hybrid ML-KEM TLS on by default.",
                Recommendation = major >= ready ? null : $"Update {label} (Apps page).",
                Evidence = [$"{app.Name} {version} (from {app.SourceBadge})"],
            };
        }
    }

    /// <summary>Parses "OpenSSH_for_Windows_9.5p2, LibreSSL 3.8.2" / "OpenSSH_10.0p1" and rates it.</summary>
    public static PqcCheck? SshCheck(string id, string label, string? versionOutput, string path)
    {
        if (string.IsNullOrWhiteSpace(versionOutput))
        {
            return null;
        }

        var m = SshVersionRegex().Match(versionOutput);
        if (!m.Success)
        {
            return null;
        }

        var version = m.Groups[1].Value;
        var cmp10 = VersionComparer.Compare(version, "10.0");
        var cmp9 = VersionComparer.Compare(version, "9.0");
        return new PqcCheck
        {
            Id = id,
            Area = AreaNetwork,
            Title = $"{label} uses post-quantum key exchange",
            Status = cmp10 >= 0 ? PqcStatus.Ready : cmp9 >= 0 ? PqcStatus.Partial : PqcStatus.NotReady,
            Detail = cmp10 >= 0
                ? $"OpenSSH {version} uses the hybrid ML-KEM key exchange (mlkem768x25519) by default."
                : cmp9 >= 0
                    ? $"OpenSSH {version} uses a hybrid post-quantum key exchange (sntrup761x25519) by default, but not the NIST-standard ML-KEM (OpenSSH 10.0+)."
                    : $"OpenSSH {version} does not use a post-quantum key exchange by default.",
            Recommendation = cmp10 >= 0 ? null : $"Update {label} to OpenSSH 10.0 or later when available.",
            Evidence = [$"{path}: {versionOutput.Trim()}"],
        };
    }

    /// <summary>Copies of OpenSSL bundled by apps. 3.5+ has ML-KEM/ML-DSA; 1.x is also end of life.</summary>
    public static PqcCheck OpenSslCheck(IReadOnlyList<(string Path, string Version)> libraries)
    {
        if (libraries.Count == 0)
        {
            return new PqcCheck { Id = "net-openssl", Area = AreaNetwork, Title = "Bundled OpenSSL libraries support PQC", Status = PqcStatus.NotApplicable, Detail = "No OpenSSL libraries were found in program folders." };
        }

        var old = libraries.Where(l => VersionComparer.Compare(l.Version, "3.5") < 0).ToList();
        var eol = libraries.Where(l => VersionComparer.Compare(l.Version, "3.0") < 0).ToList();
        return new PqcCheck
        {
            Id = "net-openssl",
            Area = AreaNetwork,
            Title = "Bundled OpenSSL libraries support PQC",
            Status = old.Count == 0 ? PqcStatus.Ready : old.Count < libraries.Count ? PqcStatus.Partial : PqcStatus.NotReady,
            Detail = old.Count == 0
                ? $"All {libraries.Count} OpenSSL copies found are 3.5 or later (ML-KEM / ML-DSA available)."
                : $"{old.Count} of {libraries.Count} OpenSSL copies bundled by apps are older than 3.5 and have no post-quantum algorithms." +
                  (eol.Count > 0 ? $" {eol.Count} are OpenSSL 1.x, which no longer receives security fixes." : string.Empty),
            Recommendation = old.Count == 0 ? null : "Update the apps that ship these libraries (the folder shows which app); OpenSSL itself cannot be updated separately.",
            Evidence = libraries.OrderBy(l => l.Version, Comparer<string>.Create(VersionComparer.Compare)).Take(12).Select(l => $"{l.Version}  {l.Path}").ToList(),
        };
    }

    public static PqcCheck DotNetCheck(IReadOnlyList<string> runtimeVersions)
    {
        if (runtimeVersions.Count == 0)
        {
            return new PqcCheck { Id = "rt-dotnet", Area = AreaRuntimes, Title = ".NET runtime has PQC APIs", Status = PqcStatus.NotApplicable, Detail = "No shared .NET runtime is installed." };
        }

        var ready = runtimeVersions.Any(v => Major(v) >= 10);
        return new PqcCheck
        {
            Id = "rt-dotnet",
            Area = AreaRuntimes,
            Title = ".NET runtime has PQC APIs",
            Status = ready ? PqcStatus.Ready : PqcStatus.NotReady,
            Detail = ready
                ? ".NET 10 or later is installed; apps built for it can use ML-KEM and ML-DSA (MLKem / MLDsa classes)."
                : "Only .NET versions before 10 are installed; they have no built-in ML-KEM / ML-DSA APIs.",
            Recommendation = ready ? "Apps built for older .NET versions still need to be updated by their publishers." : "Install the .NET 10 runtime if your apps need it.",
            Evidence = runtimeVersions.Select(v => $".NET runtime {v}").ToList(),
        };
    }

    public static PqcCheck JavaCheck(IReadOnlyList<string> javaVersions)
    {
        if (javaVersions.Count == 0)
        {
            return new PqcCheck { Id = "rt-java", Area = AreaRuntimes, Title = "Java runtime has PQC APIs", Status = PqcStatus.NotApplicable, Detail = "No Java runtime was found." };
        }

        var ready = javaVersions.Any(v => Major(v) >= 24);
        return new PqcCheck
        {
            Id = "rt-java",
            Area = AreaRuntimes,
            Title = "Java runtime has PQC APIs",
            Status = ready ? PqcStatus.Ready : PqcStatus.NotReady,
            Detail = ready ? "Java 24 or later is installed (ML-KEM and ML-DSA in the standard library)." : "Installed Java versions are older than 24 and have no built-in ML-KEM / ML-DSA.",
            Recommendation = ready ? null : "Update to a current Java release (24 or later) from your Java vendor.",
            Evidence = javaVersions.Select(v => $"Java {v}").ToList(),
        };
    }

    /// <summary>Personal certificates: weak now (RSA &lt; 2048, SHA-1/MD5) vs. quantum-vulnerable later (RSA/ECC) vs. PQC (ML-DSA).</summary>
    public static PqcCheck PersonalCertificates(IReadOnlyList<CertificateInfo> certs)
    {
        if (certs.Count == 0)
        {
            return new PqcCheck { Id = "keys-personal", Area = AreaKeys, Title = "Personal certificates", Status = PqcStatus.NotApplicable, Detail = "No personal (My store) certificates were found." };
        }

        var weak = certs.Where(IsWeak).ToList();
        var pqc = certs.Where(c => c.KeyAlgorithm.Contains("ML-DSA", StringComparison.OrdinalIgnoreCase)).ToList();
        var classical = certs.Count - pqc.Count;
        return new PqcCheck
        {
            Id = "keys-personal",
            Area = AreaKeys,
            Title = "Personal certificates",
            Status = weak.Count > 0 ? PqcStatus.NotReady : classical == 0 ? PqcStatus.Ready : PqcStatus.Partial,
            Detail = weak.Count > 0
                ? $"{weak.Count} of {certs.Count} certificates use weak cryptography today (RSA below 2048 bits or SHA-1/MD5 signatures)."
                : classical == 0
                    ? "All personal certificates use post-quantum signatures."
                    : $"{classical} certificate(s) use RSA or elliptic-curve keys. They are fine today but will need replacing with post-quantum certificates when your issuers offer them.",
            Recommendation = weak.Count > 0 ? "Replace weak certificates now (ask the issuer for RSA 2048+/SHA-256 or ECDSA)." : classical > 0 ? "Keep an inventory and plan migration; no action needed today." : null,
            Evidence = certs.OrderByDescending(IsWeak).Take(10)
                .Select(c => $"{c.Store}: {Shorten(c.Subject)} · {c.KeyAlgorithm} {c.KeySize} · {c.SignatureAlgorithm} · expires {c.NotAfter:yyyy-MM-dd}").ToList(),
        };
    }

    public static PqcCheck RootCertificates(IReadOnlyList<CertificateInfo> roots)
    {
        var rsa = roots.Count(c => c.KeyAlgorithm.Contains("RSA", StringComparison.OrdinalIgnoreCase));
        var ecc = roots.Count(c => c.KeyAlgorithm.Contains("EC", StringComparison.OrdinalIgnoreCase));
        return new PqcCheck
        {
            Id = "keys-roots",
            Area = AreaKeys,
            Title = "Trusted root certificates",
            Status = PqcStatus.Informational,
            Detail = $"{roots.Count} trusted root certificates: {rsa} RSA, {ecc} elliptic-curve, {roots.Count - rsa - ecc} other. Root certificates are managed by Microsoft and move to post-quantum algorithms through Windows Update.",
        };
    }

    public static PqcCheck Tpm(uint? tpmVersion) => new()
    {
        Id = "hw-tpm",
        Area = AreaHardware,
        Title = "TPM (security chip)",
        Status = PqcStatus.Informational,
        Detail = tpmVersion switch
        {
            2 => "A TPM 2.0 is present. Current TPM 2.0 chips use RSA/ECC only; post-quantum TPMs will come with new hardware (VERIFY with the TCG specifications).",
            1 => "A TPM 1.2 is present. It uses RSA/SHA-1 only and cannot be upgraded to post-quantum algorithms.",
            _ => "No TPM was detected.",
        },
        Evidence = [$"Tbsi_GetDeviceInfo → TPM version {(tpmVersion?.ToString(CultureInfo.InvariantCulture) ?? "none")}"],
    };

    public static bool IsWeak(CertificateInfo c) =>
        (c.KeyAlgorithm.Contains("RSA", StringComparison.OrdinalIgnoreCase) && c.KeySize < 2048)
        || c.SignatureAlgorithm.Contains("sha1", StringComparison.OrdinalIgnoreCase)
        || c.SignatureAlgorithm.Contains("md5", StringComparison.OrdinalIgnoreCase);

    public static int Major(string version) =>
        int.TryParse(version.Split('.', '-', ' ', '_')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : 0;

    private static string Shorten(string subject) => subject.Length > 60 ? subject[..60] + "…" : subject;

    [GeneratedRegex(@"OpenSSH_(?:for_Windows_)?(\d+\.\d+)")]
    private static partial Regex SshVersionRegex();
}
