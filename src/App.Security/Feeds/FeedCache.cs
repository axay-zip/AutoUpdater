using System.Net.Http.Headers;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Security.Feeds;

/// <summary>
/// Downloads public data files into %LocalAppData%\AutoUpdater\security and reuses them until they are older than
/// the given age. When offline, the last good copy is used and reported as stale. Nothing about the PC is sent:
/// these are plain GET requests for public files.
/// </summary>
public sealed class FeedCache
{
    private readonly HttpClient http;
    private readonly ILogger<FeedCache> logger;

    public FeedCache(AppPaths paths, ILogger<FeedCache> logger, HttpClient? http = null)
    {
        this.logger = logger;
        Directory = Path.Combine(paths.LocalDataDirectory, "security");
        System.IO.Directory.CreateDirectory(Directory);
        this.http = http ?? CreateClient();
    }

    public string Directory { get; }

    /// <summary>Generic product user agent (no user, machine or contact details).</summary>
    public static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AutoUpdater", typeof(FeedCache).Assembly.GetName().Version?.ToString(3) ?? "0.1"));
        return client;
    }

    public HttpClient Http => http;

    /// <summary>Returns the local file path and the time it was downloaded, downloading first when missing or stale.</summary>
    public async Task<(string? Path, DateTimeOffset? UpdatedAt, string? Error)> GetAsync(string fileName, Uri url, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Directory, fileName);
        var exists = File.Exists(path);
        var age = exists ? DateTimeOffset.Now - File.GetLastWriteTime(path) : TimeSpan.MaxValue;
        if (exists && age < maxAge)
        {
            return (path, File.GetLastWriteTime(path), null);
        }

        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var tmp = path + ".download";
            await using (var file = File.Create(tmp))
            {
                await response.Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tmp, path, overwrite: true);
            logger.LogInformation("Downloaded {File} from {Host}", fileName, url.Host);
            return (path, DateTimeOffset.Now, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            logger.LogWarning(ex, "Could not download {File}", fileName);
            return exists
                ? (path, File.GetLastWriteTime(path), $"Offline: using the copy from {File.GetLastWriteTime(path):g}.")
                : (null, null, $"Could not download ({ex.GetType().Name}). Check the internet connection.");
        }
    }
}
