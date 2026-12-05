using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace AutoUpdater.Security.Pqc;

/// <summary>Reads PQC-relevant facts from this PC (read-only).</summary>
public static class PqcCollectors
{
    /// <summary>Runs "ssh -V" (prints the version to stderr) with a short timeout.</summary>
    public static string? SshVersion(string sshExe)
    {
        if (!File.Exists(sshExe))
        {
            return null;
        }

        try
        {
            var psi = new ProcessStartInfo(sshExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            psi.ArgumentList.Add("-V");
            using var p = Process.Start(psi);
            if (p is null)
            {
                return null;
            }

            var text = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return text.Trim();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Finds libssl/libcrypto DLLs in program folders (bounded depth and count) with their file versions.</summary>
    public static IReadOnlyList<(string Path, string Version)> OpenSslLibraries(CancellationToken ct, int maxDepth = 5, int maxDirectories = 20000)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);

        var found = new List<(string, string)>();
        var visited = 0;
        var queue = new Queue<(string Dir, int Depth)>(roots.Select(r => (r, 0)));
        while (queue.Count > 0 && visited < maxDirectories)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();
            visited++;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "lib*.dll"))
                {
                    var name = Path.GetFileName(file);
                    if (name.StartsWith("libssl", StringComparison.OrdinalIgnoreCase) || name.StartsWith("libcrypto", StringComparison.OrdinalIgnoreCase))
                    {
                        var info = FileVersionInfo.GetVersionInfo(file);
                        var version = (info.ProductVersion ?? info.FileVersion)?.Trim();
                        if (!string.IsNullOrEmpty(version) && char.IsDigit(version[0]))
                        {
                            found.Add((file, version.Split(' ')[0]));
                        }
                    }
                }

                if (depth < maxDepth)
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0)
                        {
                            queue.Enqueue((sub, depth + 1));
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
            }
        }

        // One entry per folder (libssl + libcrypto of the same build are the same library).
        return found.GroupBy(f => Path.GetDirectoryName(f.Item1), StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    public static IReadOnlyList<string> DotNetRuntimes()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.NETCore.App");
        return Directory.Exists(dir) ? Directory.GetDirectories(dir).Select(Path.GetFileName).OfType<string>().OrderBy(v => v).ToList() : [];
    }

    /// <summary>Java versions from the JavaSoft registry keys and installed app names (Temurin, Zulu, Corretto, Oracle...).</summary>
    public static IReadOnlyList<string> JavaVersions(IEnumerable<Core.Models.SoftwareItem> software)
    {
        var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { @"SOFTWARE\JavaSoft\JDK", @"SOFTWARE\JavaSoft\JRE", @"SOFTWARE\JavaSoft\Java Runtime Environment", @"SOFTWARE\JavaSoft\Java Development Kit" })
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            foreach (var v in k?.GetSubKeyNames() ?? [])
            {
                versions.Add(v);
            }
        }

        foreach (var app in software.Where(s => s.CurrentVersion is not null &&
                     (s.Name.Contains("Java", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("JDK", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("OpenJDK", StringComparison.OrdinalIgnoreCase))
                     && !s.Name.Contains("JavaScript", StringComparison.OrdinalIgnoreCase)))
        {
            versions.Add(app.CurrentVersion!);
        }

        return versions.ToList();
    }

    public static IReadOnlyList<CertificateInfo> Certificates(StoreName storeName, StoreLocation location)
    {
        var list = new List<CertificateInfo>();
        try
        {
            using var store = new X509Store(storeName, location);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            foreach (var cert in store.Certificates)
            {
                using (cert)
                {
                    list.Add(new CertificateInfo($"{location}\\{storeName}", cert.Subject, KeyAlgorithm(cert), KeySize(cert), cert.SignatureAlgorithm.FriendlyName ?? cert.SignatureAlgorithm.Value ?? "?", cert.NotAfter));
                }
            }
        }
        catch (Exception ex) when (ex is CryptographicException or UnauthorizedAccessException)
        {
        }

        return list;
    }

    private static string KeyAlgorithm(X509Certificate2 cert) => cert.PublicKey.Oid.Value switch
    {
        "1.2.840.113549.1.1.1" => "RSA",
        "1.2.840.10045.2.1" => "ECC",
        "2.16.840.1.101.3.4.3.17" or "2.16.840.1.101.3.4.3.18" or "2.16.840.1.101.3.4.3.19" => "ML-DSA",
        _ => cert.PublicKey.Oid.FriendlyName ?? cert.PublicKey.Oid.Value ?? "?",
    };

    private static int KeySize(X509Certificate2 cert)
    {
        try
        {
            using var rsa = cert.GetRSAPublicKey();
            if (rsa is not null)
            {
                return rsa.KeySize;
            }

            using var ec = cert.GetECDsaPublicKey();
            return ec?.KeySize ?? 0;
        }
        catch (CryptographicException)
        {
            return 0;
        }
    }

    public static uint? TpmVersion()
    {
        try
        {
            return Interop.SecurityNative.Tbsi_GetDeviceInfo((uint)System.Runtime.InteropServices.Marshal.SizeOf<Interop.SecurityNative.TbsDeviceInfo>(), out var info) == 0 ? info.TpmVersion : null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }
}
