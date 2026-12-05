using System.Text.Json;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using AutoUpdater.Security.Feeds;

namespace AutoUpdater.Security.Checks;

/// <summary>Windows-level findings: pending security updates, OS end of servicing, driver blocklist, memory integrity, CPU mitigations.</summary>
public static class SystemChecks
{
    private static readonly RemediationLink WindowsUpdateLink = new("Open Settings › Windows Update", "ms-settings:windowsupdate");

    /// <summary>Pending security updates reported by Windows Update Agent (Microsoft's own CVE mapping).</summary>
    public static IEnumerable<SecurityFinding> PendingSecurityUpdates(WindowsUpdateStatus? status, KevCatalog kev)
    {
        foreach (var u in status?.PendingDetails ?? [])
        {
            if (u.MsrcSeverity is null && u.CveIds.Count == 0)
            {
                continue; // not a security update (drivers, feature or definition updates without CVEs)
            }

            var kevHits = u.CveIds.Where(c => kev.TryGet(c, out _)).ToList();
            var severity = u.MsrcSeverity?.ToUpperInvariant() switch
            {
                "CRITICAL" => FindingSeverity.Critical,
                "IMPORTANT" => FindingSeverity.High,
                "MODERATE" => FindingSeverity.Medium,
                "LOW" => FindingSeverity.Low,
                _ => FindingSeverity.Medium,
            };
            if (kevHits.Count > 0 && severity < FindingSeverity.High)
            {
                severity = FindingSeverity.High;
            }

            yield return new SecurityFinding
            {
                Id = $"wu:{string.Join(',', u.KbIds.DefaultIfEmpty(u.Title))}",
                Title = kevHits.Count > 0 ? $"Install Windows update: fixes actively exploited vulnerabilities" : $"Pending security update ({u.MsrcSeverity ?? "security"})",
                Category = FindingCategory.WindowsUpdate,
                Severity = severity,
                Confidence = MatchConfidence.Likely,
                AffectedName = u.Title,
                CveIds = u.CveIds,
                KnownExploited = kevHits.Count > 0,
                Summary = $"Windows Update offers \"{u.Title}\"{(u.KbIds.Count > 0 ? $" ({string.Join(", ", u.KbIds)})" : string.Empty)}, which is not installed yet. " +
                          (u.CveIds.Count > 0 ? $"Microsoft lists {u.CveIds.Count} CVE(s) fixed by it" + (kevHits.Count > 0 ? $"; {kevHits.Count} are actively exploited according to CISA." : ".") : "Microsoft rates it as a security update."),
                Steps = ["Open Settings › Windows Update and click Install (or Download & install).", "Restart when Windows asks, then run Scan again."],
                Links = [WindowsUpdateLink, .. u.CveIds.Take(3).Select(c => new RemediationLink($"{c} (Microsoft)", $"https://msrc.microsoft.com/update-guide/vulnerability/{c}"))],
                Source = "Windows Update (Microsoft security data)" + (kevHits.Count > 0 ? " + CISA KEV" : string.Empty),
            };
        }
    }

    /// <summary>End-of-servicing check from Data/windows-lifecycle.json. Unknown builds produce nothing.</summary>
    public static SecurityFinding? OsLifecycle(HardwareInventory? inventory, string lifecycleJson, DateTime today)
    {
        if (inventory is null || !int.TryParse(inventory.Os.BuildNumber, out var build))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(lifecycleJson);
        var entry = doc.RootElement.GetProperty("builds").EnumerateArray().FirstOrDefault(b => b.GetProperty("build").GetInt32() == build);
        if (entry.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        var enterprise = inventory.Os.Caption.Contains("Enterprise", StringComparison.OrdinalIgnoreCase) || inventory.Os.Caption.Contains("Education", StringComparison.OrdinalIgnoreCase);
        var end = DateTime.Parse(entry.GetProperty(enterprise ? "enterprise" : "homePro").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        var name = entry.GetProperty("name").GetString()!;
        var daysLeft = (end - today).TotalDays;
        if (daysLeft > 120)
        {
            return null;
        }

        var ended = daysLeft < 0;
        return new SecurityFinding
        {
            Id = "os:lifecycle",
            Title = ended ? $"{name} no longer receives security updates" : $"{name} security updates end soon",
            Category = FindingCategory.OperatingSystem,
            Severity = ended ? FindingSeverity.High : FindingSeverity.Medium,
            Confidence = MatchConfidence.Likely,
            AffectedName = inventory.Os.Caption,
            InstalledVersion = $"{inventory.Os.DisplayVersion} (build {build})",
            Summary = ended
                ? $"Servicing for {name} ({(enterprise ? "Enterprise/Education" : "Home/Pro")}) ended on {end:yyyy-MM-dd}. New Windows vulnerabilities are no longer fixed for this version."
                : $"Servicing for {name} ({(enterprise ? "Enterprise/Education" : "Home/Pro")}) ends on {end:yyyy-MM-dd} ({(int)daysLeft} days).",
            Steps = ["Open Settings › Windows Update and install the latest Windows version (feature update) offered.", "If no newer version is offered, check that this PC meets the requirements or ask your IT department."],
            Links = [WindowsUpdateLink, new("Microsoft Lifecycle (Windows)", "https://learn.microsoft.com/lifecycle/products/")],
            Source = "Microsoft Lifecycle dates (local table, VERIFY on release)",
        };
    }

    /// <summary>Microsoft vulnerable driver blocklist (HKLM\SYSTEM\CurrentControlSet\Control\CI\Config VulnerableDriverBlocklistEnable).</summary>
    public static SecurityFinding? DriverBlocklist(int? blocklistValue) => blocklistValue == 0
        ? new SecurityFinding
        {
            Id = "cfg:driver-blocklist",
            Title = "Microsoft vulnerable driver blocklist is turned off",
            Category = FindingCategory.Configuration,
            Severity = FindingSeverity.Medium,
            Confidence = MatchConfidence.Likely,
            AffectedName = "Windows Security › Core isolation",
            Summary = "Windows can block drivers that are known to be vulnerable or abused by attackers. This protection is turned off on this PC.",
            Steps = ["Open Windows Security › Device security › Core isolation details.", "Turn on \"Microsoft Vulnerable Driver Blocklist\" and restart if asked."],
            Links = [new("Microsoft: recommended driver block rules", "https://learn.microsoft.com/windows/security/application-security/application-control/app-control-for-business/design/microsoft-recommended-driver-block-rules")],
            Source = "Windows registry (CI\\Config)",
        }
        : null;

    /// <summary>Memory integrity (HVCI) from Win32_DeviceGuard.SecurityServicesRunning (2 = HVCI).</summary>
    public static SecurityFinding? MemoryIntegrity(bool? hvciRunning) => hvciRunning == false
        ? new SecurityFinding
        {
            Id = "cfg:hvci",
            Title = "Memory integrity (core isolation) is off",
            Category = FindingCategory.Configuration,
            Severity = FindingSeverity.Low,
            Confidence = MatchConfidence.Likely,
            AffectedName = "Windows Security › Core isolation",
            Summary = "Memory integrity uses virtualization to stop malicious code from getting into the Windows kernel. It is not running on this PC (it may be off, or blocked by an incompatible driver).",
            Steps = ["Open Windows Security › Device security › Core isolation details.", "Turn on Memory integrity. If Windows lists incompatible drivers, update or remove them first, then restart."],
            Source = "WMI Win32_DeviceGuard",
        }
        : null;

    /// <summary>
    /// Interprets the speculative-execution mitigation flags Windows reports (same data Microsoft's SpeculationControl
    /// guidance reads). Bit meanings follow Microsoft's published guidance — VERIFY when upgrading Windows targets.
    ///   SystemSpeculationControlInformation: 0x1 = branch target injection (Spectre v2) mitigation enabled,
    ///   0x2 = disabled by system policy, 0x4 = disabled: no hardware/microcode support.
    ///   SystemKernelVaShadowInformation: 0x1 = KVA shadow (Meltdown mitigation) enabled, 0x10 = required on this CPU,
    ///   0x20 = the "required" flag is reported.
    /// </summary>
    public static IEnumerable<SecurityFinding> CpuMitigations(uint? spec, uint? kva, string? cpuName)
    {
        if (spec is { } s && (s & 0x1) == 0)
        {
            var reason = (s & 0x4) != 0 ? "the processor microcode/firmware does not support it" : (s & 0x2) != 0 ? "it is disabled by a system policy setting" : "it is not enabled";
            yield return new SecurityFinding
            {
                Id = "cpu:spectre-v2",
                Title = "Spectre variant 2 protection is not active",
                Category = FindingCategory.Processor,
                Severity = FindingSeverity.Medium,
                Confidence = MatchConfidence.Likely,
                AffectedName = cpuName ?? "Processor",
                CveIds = ["CVE-2017-5715"],
                Summary = $"Windows reports that branch target injection mitigation is not active because {reason}.",
                Steps = (s & 0x4) != 0
                    ? ["Install the latest BIOS/UEFI from your PC or motherboard maker (see the BIOS Advisor page) — it contains CPU microcode updates.", "Install all pending Windows updates, then restart."]
                    : ["Install all pending Windows updates and restart.", "If it stays off, check whether a registry/IT policy disables speculative-execution mitigations (FeatureSettingsOverride)."],
                Links = [new("CVE-2017-5715 on NVD", "https://nvd.nist.gov/vuln/detail/CVE-2017-5715")],
                Source = "Windows kernel (speculation control information)",
            };
        }

        if (kva is { } k && (k & 0x20) != 0 && (k & 0x10) != 0 && (k & 0x1) == 0)
        {
            yield return new SecurityFinding
            {
                Id = "cpu:meltdown",
                Title = "Meltdown protection is not active",
                Category = FindingCategory.Processor,
                Severity = FindingSeverity.High,
                Confidence = MatchConfidence.Likely,
                AffectedName = cpuName ?? "Processor",
                CveIds = ["CVE-2017-5754"],
                Summary = "This processor needs kernel VA shadowing (the Meltdown mitigation), but Windows reports it is not enabled.",
                Steps = ["Install all pending Windows updates and restart.", "Check for IT policy or registry settings that disable speculative-execution mitigations."],
                Links = [new("CVE-2017-5754 on NVD", "https://nvd.nist.gov/vuln/detail/CVE-2017-5754")],
                Source = "Windows kernel (KVA shadow information)",
            };
        }
    }
}
