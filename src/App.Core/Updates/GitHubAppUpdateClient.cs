using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AutoUpdater.Core;

namespace AutoUpdater.Core.Updates;

/// <summary>
/// Checks GitHub Releases for a newer AutoUpdater installer and downloads it only after SHA256SUMS.txt matches.
/// Nothing is launched here; the UI starts the verified file.
/// </summary>
public sealed class GitHubAppUpdateClient
{
    private readonly HttpClient http;

    public GitHubAppUpdateClient(HttpClient http)
    {
        this.http = http;
        if (http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"AutoUpdater/{AppVersionInfo.Display}");
        }
    }

    public async Task<AppUpdateCheck> CheckAsync(string? repository, CancellationToken cancellationToken) =>
        await CheckAsync(repository, AppVersionInfo.Current, RuntimeInformation.ProcessArchitecture, cancellationToken).ConfigureAwait(false);

    public async Task<AppUpdateCheck> CheckAsync(string? repository, Version current, Architecture architecture, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(repository))
        {
            return new AppUpdateCheck(false, current, null, "Set a GitHub repository (owner/name) in Settings to check for a new version.", null);
        }

        if (!AppUpdateRules.IsSafeRepository(repository))
        {
            return new AppUpdateCheck(false, current, null, "The update repository must look like owner/name.", null);
        }

        var repo = repository.Trim();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd($"AutoUpdater/{AppVersionInfo.Display}");

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return new AppUpdateCheck(false, current, null, $"No GitHub releases were found for {repo}.", null);
        }

        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var pick = AppUpdateRules.ParseRelease(json, repo, current, architecture);
        if (pick.Offer is not null)
        {
            return new AppUpdateCheck(true, current, pick.Offer.Latest, $"Version {pick.Offer.VersionText} is available.", pick.Offer);
        }

        if (pick.Latest is not null && AppUpdateRules.IsNewer(current, pick.Latest))
        {
            return new AppUpdateCheck(false, current, pick.Latest, $"Version {pick.Latest} is published, but it has no verified installer for this PC.", null);
        }

        return new AppUpdateCheck(false, current, pick.Latest, $"AutoUpdater {current.Major}.{current.Minor}.{Math.Max(current.Build, 0)} is the latest release for this PC.", null);
    }

    /// <summary>Downloads the checksum, then the installer, and returns the verified installer path.</summary>
    public async Task<string> DownloadVerifiedAsync(AppUpdateOffer offer, string directory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var checksumBody = await http.GetStringAsync(offer.ChecksumUri, cancellationToken).ConfigureAwait(false);
        var expected = AppUpdateRules.ReadChecksum(checksumBody, offer.InstallerFileName)
            ?? throw new InvalidDataException($"SHA256SUMS.txt has no entry for {offer.InstallerFileName}.");

        var finalPath = Path.Combine(directory, offer.InstallerFileName);
        var partialPath = finalPath + ".partial";
        try
        {
            await using (var input = await http.GetStreamAsync(offer.InstallerUri, cancellationToken).ConfigureAwait(false))
            await using (var file = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > AppUpdateRules.MaxInstallerBytes)
                    {
                        throw new InvalidDataException("The installer is larger than 500 MB and was not saved.");
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    hasher.AppendData(buffer.AsSpan(0, read));
                }

                var actual = hasher.GetHashAndReset();
                if (!AppUpdateRules.HashesEqual(expected, actual))
                {
                    throw new InvalidDataException("The downloaded installer does not match SHA256SUMS.txt.");
                }
            }

            File.Move(partialPath, finalPath, overwrite: true);
            return finalPath;
        }
        catch
        {
            try
            {
                File.Delete(partialPath);
            }
            catch (IOException)
            {
                // The incomplete download is left only when the disk refuses the delete.
            }

            throw;
        }
    }
}
