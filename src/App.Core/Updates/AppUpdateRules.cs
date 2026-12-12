using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AutoUpdater.Core.Updates;

/// <summary>A newer AutoUpdater release chosen from a GitHub release payload.</summary>
public sealed record AppUpdateOffer(Version Latest, string VersionText, Uri InstallerUri, Uri ChecksumUri, string InstallerFileName);

/// <summary>Tag version from a release, plus an offer when both the installer and checksum file are present.</summary>
public readonly record struct ReleasePick(Version? Latest, AppUpdateOffer? Offer);

/// <summary>Result of asking GitHub whether a newer installer exists.</summary>
public sealed record AppUpdateCheck(bool Available, Version Current, Version? Latest, string Message, AppUpdateOffer? Offer);

/// <summary>Pure checks for the self-upgrade flow: repository shape, versions, asset names, checksum lines.</summary>
public static partial class AppUpdateRules
{
    public const long MaxInstallerBytes = 500L * 1024 * 1024;

    public static bool IsSafeRepository(string? value) =>
        value is not null && RepositoryRegex().IsMatch(value.Trim());

    /// <summary><c>v1.2.3</c>, <c>1.2.3+commit</c> and <c>1.2</c> all become a three-part version. Pre-release tags are ignored.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = text.Trim();
        if (value[0] is 'v' or 'V')
        {
            value = value[1..];
        }

        // Pre-release tags (1.2.0-beta) are not offered as an automatic upgrade.
        if (value.Contains('-'))
        {
            return null;
        }

        var plus = value.IndexOf('+');
        if (plus >= 0)
        {
            value = value[..plus];
        }

        if (!Version.TryParse(value, out var version))
        {
            return null;
        }

        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
    }

    public static bool IsNewer(Version current, Version latest) => latest > current;

    public static string ArchitectureName(Architecture architecture) =>
        architecture == Architecture.Arm64 ? "arm64" : "x64";

    public static string InstallerFileName(Version version, Architecture architecture) =>
        $"AutoUpdater-Setup-{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}-{ArchitectureName(architecture)}.exe";

    /// <summary>
    /// Reads a SHA-256 line for <paramref name="fileName"/> from a <c>SHA256SUMS.txt</c> body.
    /// Accepts <c>hash  file</c>, <c>hash *file</c> and <c>hash file</c>.
    /// </summary>
    public static string? ReadChecksum(string checksumText, string fileName)
    {
        foreach (var raw in checksumText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var line = raw;
            if (line.StartsWith('\\'))
            {
                line = line[1..];
            }

            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts[0].Length != 64)
            {
                continue;
            }

            var name = parts[1].Trim();
            if (name.StartsWith('*'))
            {
                name = name[1..];
            }

            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0];
            }
        }

        return null;
    }

    public static bool HashesEqual(string expectedHex, byte[] actual) =>
        expectedHex.Length == 64
        && Convert.ToHexString(actual).Equals(expectedHex, StringComparison.OrdinalIgnoreCase);

    /// <summary>Picks the installer and SHA256SUMS.txt from a GitHub release JSON document.</summary>
    public static ReleasePick ParseRelease(string json, string repository, Version current, Architecture architecture)
    {
        if (!IsSafeRepository(repository))
        {
            return default;
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        var latest = ParseVersion(tag);
        if (latest is null || !IsNewer(current, latest))
        {
            return new ReleasePick(latest, null);
        }

        if (!root.TryGetProperty("assets", out var assets))
        {
            return new ReleasePick(latest, null);
        }

        var fileName = InstallerFileName(latest, architecture);
        string? installer = null;
        string? checksum = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var urlElement) ? urlElement.GetString() : null;
            if (name is null || url is null || !IsReleaseAssetUrl(url, repository))
            {
                continue;
            }

            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
            {
                installer = url;
            }
            else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                checksum = url;
            }
        }

        if (installer is null || checksum is null)
        {
            return new ReleasePick(latest, null);
        }

        return new ReleasePick(latest, new AppUpdateOffer(latest, $"{latest.Major}.{latest.Minor}.{latest.Build}", new Uri(installer), new Uri(checksum), fileName));
    }

    /// <summary>Release asset URLs must stay on this repository's GitHub download path.</summary>
    public static bool IsReleaseAssetUrl(string url, string repository) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith($"/{repository.Trim()}/releases/download/", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex RepositoryRegex();
}
