using System.Diagnostics;
using System.Management;
using System.Security.Cryptography;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using AutoUpdater.Security.Feeds;
using Microsoft.Win32;

namespace AutoUpdater.Security.Checks;

/// <summary>A kernel driver installed on this PC (Win32_SystemDriver).</summary>
public sealed record InstalledDriverFile(string Name, string DisplayName, string Path, bool IsRunning);

/// <summary>A running process with its executable path and product name (when readable without elevation).</summary>
public sealed record RunningProgram(string ProcessName, string? Path, string? ProductName);

/// <summary>Reads local state for the security checks. Everything is read-only.</summary>
public static class LocalCollectors
{
    public static IReadOnlyList<InstalledDriverFile> InstalledDrivers()
    {
        var list = new List<InstalledDriverFile>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, DisplayName, PathName, State FROM Win32_SystemDriver");
            using var results = searcher.Get();
            foreach (var o in results.Cast<ManagementBaseObject>())
            {
                var path = NormalizeDriverPath(o["PathName"] as string);
                if (path is not null && File.Exists(path))
                {
                    list.Add(new InstalledDriverFile(o["Name"] as string ?? string.Empty, o["DisplayName"] as string ?? string.Empty, path, string.Equals(o["State"] as string, "Running", StringComparison.OrdinalIgnoreCase)));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
        }

        return list;
    }

    /// <summary>"\??\C:\...", "\SystemRoot\System32\drivers\x.sys", "system32\DRIVERS\x.sys" → absolute path.</summary>
    public static string? NormalizeDriverPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var p = raw.Trim().Trim('"');
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (p.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            p = p[4..];
        }

        if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
        {
            p = Path.Combine(windows, p[@"\SystemRoot\".Length..]);
        }
        else if (p.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase))
        {
            p = Path.Combine(windows, p);
        }

        return Path.IsPathRooted(p) ? p : null;
    }

    public static string? Sha256(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Running programs. Paths of elevated/system processes are not readable as a standard user and stay null.</summary>
    public static IReadOnlyList<RunningProgram> RunningPrograms()
    {
        var list = new List<RunningProgram>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                string? path = null;
                string? product = null;
                try
                {
                    var module = p.MainModule;
                    path = module?.FileName;
                    product = module?.FileVersionInfo.ProductName;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                }

                list.Add(new RunningProgram(p.ProcessName, path, product));
            }
        }

        return list;
    }

    /// <summary>True when any running program lives in the install folder or reports the app's product name.</summary>
    public static bool IsRunning(SecurityFinding finding, IReadOnlyList<RunningProgram> programs)
    {
        var folder = finding.InstallLocation?.Trim().TrimEnd('\\');
        var name = Normalize(finding.AffectedName);
        return programs.Any(p =>
            (folder is { Length: > 3 } && p.Path is not null && p.Path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) ||
            (name.Length >= 4 && p.ProductName is { Length: > 0 } prod && Normalize(prod) is { Length: >= 4 } np && (name.StartsWith(np, StringComparison.Ordinal) || np.StartsWith(name, StringComparison.Ordinal))));
    }

    public static int? DriverBlocklistSetting() =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\CI\Config", "VulnerableDriverBlocklistEnable", null) is int v ? v : null;

    public static bool? HvciRunning()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard", "SELECT SecurityServicesRunning FROM Win32_DeviceGuard");
            using var results = searcher.Get();
            var o = results.Cast<ManagementBaseObject>().FirstOrDefault();
            return o?["SecurityServicesRunning"] is uint[] running ? running.Contains(2u) : null;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Hashes every installed kernel driver and reports LOLDrivers matches.</summary>
    public static IEnumerable<SecurityFinding> VulnerableDrivers(IReadOnlyList<InstalledDriverFile> drivers, LolDriversCatalog catalog, bool blocklistOn, Func<string, string?>? hash = null)
    {
        hash ??= Sha256;
        foreach (var d in drivers)
        {
            if (hash(d.Path) is not { } sha || !catalog.TryMatch(sha, out var hit))
            {
                continue;
            }

            var malicious = hit.Category.Contains("malicious", StringComparison.OrdinalIgnoreCase);
            yield return new SecurityFinding
            {
                Id = $"drv:{sha}",
                Title = malicious ? $"Known malicious driver: {Path.GetFileName(d.Path)}" : $"Known vulnerable driver: {Path.GetFileName(d.Path)}",
                Category = FindingCategory.Driver,
                Severity = malicious ? FindingSeverity.Critical : d.IsRunning ? FindingSeverity.High : FindingSeverity.Medium,
                Confidence = MatchConfidence.Likely,
                AffectedName = string.IsNullOrWhiteSpace(d.DisplayName) ? d.Name : d.DisplayName,
                IsRunning = d.IsRunning,
                Summary = $"The driver file {d.Path} matches a {(malicious ? "malicious" : "vulnerable")} driver listed by the LOLDrivers project (SHA-256 {sha[..16]}…). " +
                          (malicious
                              ? "Malicious drivers are used by attackers to take full control of Windows."
                              : "Attackers can load vulnerable signed drivers to disable security software or gain kernel access.") +
                          (d.IsRunning ? " It is loaded right now." : " It is installed but not currently loaded.") +
                          (blocklistOn ? " The Microsoft vulnerable driver blocklist is on, which blocks many (not all) of these." : string.Empty),
                Steps = malicious
                    ? ["Run a full scan with Microsoft Defender (Windows Security › Virus & threat protection › Scan options › Full scan).", "Remove the software that installed this driver.", "If you did not install it, consider the PC compromised and get professional help."]
                    : ["Update or uninstall the software that installed this driver (check Apps for the vendor's tool).", "Turn on the Microsoft vulnerable driver blocklist and Memory integrity in Windows Security › Device security.", "Restart Windows."],
                Links = [new("LOLDrivers entry", $"https://www.loldrivers.io/drivers/{hit.Id}/")],
                Source = "LOLDrivers (SHA-256 match)",
            };
        }
    }

    private static string Normalize(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
