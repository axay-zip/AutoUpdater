using System.Diagnostics;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Providers.Windows;

/// <summary>
/// Portable / custom installations: scans user-configured folders (Settings → Portable folders) one level deep and
/// reads each application's version resource. Inventory + manual update guidance only.
/// </summary>
public sealed class PortableAppsProvider(ISettingsStore settings, ILogger<PortableAppsProvider> logger) : ISoftwareProvider
{
    public const string ProviderName = "Portable";

    public string Name => ProviderName;

    public SoftwareSource Source => SoftwareSource.Portable;

    public int MergePriority => 10;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(settings.Current.PortableFolders.Any(Directory.Exists));

    public Task<IReadOnlyList<SoftwareItem>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var items = new List<SoftwareItem>();
        foreach (var folder in settings.Current.PortableFolders.Where(Directory.Exists))
        {
            foreach (var appDir in SafeEnumerate(() => Directory.EnumerateDirectories(folder)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var exe = PickMainExecutable(appDir);
                if (exe is null)
                {
                    continue;
                }

                var info = FileVersionInfo.GetVersionInfo(exe);
                items.Add(new SoftwareItem
                {
                    Id = exe,
                    Name = string.IsNullOrWhiteSpace(info.ProductName) ? Path.GetFileName(appDir) : info.ProductName.Trim(),
                    Publisher = string.IsNullOrWhiteSpace(info.CompanyName) ? null : info.CompanyName.Trim(),
                    CurrentVersion = info.ProductVersion?.Trim() ?? info.FileVersion?.Trim(),
                    Source = SoftwareSource.Portable,
                    UpdateMethod = UpdateMethod.Manual,
                    Eligibility = UpdateEligibility.Unknown,
                    ProviderName = ProviderName,
                    InstallLocation = appDir,
                });
            }
        }

        logger.LogInformation("Portable: {Count} apps", items.Count);
        return Task.FromResult<IReadOnlyList<SoftwareItem>>(items);
    }

    public bool CanUpdate(SoftwareItem item) => false;

    public Task<ProviderOperationResult> UpdateAsync(SoftwareItem item, UpdateRequestOptions options, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken) =>
        Task.FromResult(ProviderOperationResult.Fail(null, Core.Orchestration.SoftwareUpdateOrchestrator.NoSilentPackageMarker, FailureStage.Check));

    /// <summary>Prefers an exe named like its folder, otherwise the largest exe.</summary>
    private static string? PickMainExecutable(string dir)
    {
        var exes = SafeEnumerate(() => Directory.EnumerateFiles(dir, "*.exe")).ToList();
        var folderName = Path.GetFileName(dir);
        return exes.FirstOrDefault(e => Path.GetFileNameWithoutExtension(e).Contains(folderName, StringComparison.OrdinalIgnoreCase))
               ?? exes.OrderByDescending(e => new FileInfo(e).Length).FirstOrDefault();
    }

    private static IEnumerable<string> SafeEnumerate(Func<IEnumerable<string>> enumerate)
    {
        try
        {
            return enumerate().ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }
}
