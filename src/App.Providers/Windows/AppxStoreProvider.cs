using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace AutoUpdater.Providers.Windows;

/// <summary>
/// Microsoft Store / Appx / MSIX packages for the current user (Windows.Management.Deployment.PackageManager).
///  * Store-signed packages: inventory; updates are applied through winget's "msstore" source (merged by name) or
///    the Store's own "Get updates" page (manual steps).
///  * Sideloaded MSIX with an .appinstaller feed: update availability via Package.CheckUpdateAvailabilityAsync and
///    update via PackageManager.AddPackageByAppInstallerFileAsync.
///  * Group policy that removes/disables the Store is detected and reported as PolicyBlocked instead of failing.
/// </summary>
public sealed class AppxStoreProvider(ILogger<AppxStoreProvider> logger) : ISoftwareProvider
{
    public const string ProviderName = "Appx";

    public string Name => ProviderName;

    public SoftwareSource Source => SoftwareSource.Appx;

    public int MergePriority => 5;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763));

    public async Task<IReadOnlyList<SoftwareItem>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var storeBlocked = IsStoreBlockedByPolicy();
        var pm = new PackageManager();
        var items = new List<SoftwareItem>();

        foreach (var package in pm.FindPackagesForUser(string.Empty))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (package.IsFramework || package.IsResourcePackage || package.SignatureKind == PackageSignatureKind.System)
                {
                    continue;
                }

                var isStore = package.SignatureKind == PackageSignatureKind.Store;
                var eligibility = isStore && storeBlocked ? UpdateEligibility.PolicyBlocked : UpdateEligibility.Unknown;
                var method = isStore ? UpdateMethod.MicrosoftStore : UpdateMethod.None;
                string? note = null;

                if (!isStore && package.GetAppInstallerInfo() is not null)
                {
                    method = UpdateMethod.AppInstaller;
                    var check = await package.CheckUpdateAvailabilityAsync().AsTask(cancellationToken).ConfigureAwait(false);
                    eligibility = check.Availability switch
                    {
                        PackageUpdateAvailability.Available or PackageUpdateAvailability.Required => UpdateEligibility.UpdateAvailable,
                        PackageUpdateAvailability.NoUpdates => UpdateEligibility.UpToDate,
                        _ => UpdateEligibility.Unknown,
                    };
                }
                else if (isStore && storeBlocked)
                {
                    note = "Microsoft Store is disabled by policy on this PC.";
                }

                var v = package.Id.Version;
                items.Add(new SoftwareItem
                {
                    Id = package.Id.FamilyName,
                    Name = SafeDisplayName(package),
                    Publisher = SafeGet(() => package.PublisherDisplayName),
                    CurrentVersion = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                    Source = isStore ? SoftwareSource.MicrosoftStore : SoftwareSource.Appx,
                    SourceDetail = isStore ? "msstore" : "MSIX",
                    UpdateMethod = method,
                    Eligibility = eligibility,
                    ProviderName = ProviderName,
                    InstallLocation = SafeGet(() => package.InstalledLocation?.Path),
                    Note = note,
                });
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or FileNotFoundException)
            {
                logger.LogDebug(ex, "Skipping package {Package}", SafeGet(() => package.Id.FullName));
            }
        }

        logger.LogInformation("Appx/MSIX: {Count} packages (Store policy blocked: {Blocked})", items.Count, storeBlocked);
        return items;
    }

    /// <summary>Only App Installer-fed MSIX packages can be updated directly; Store items go through winget or the Store UI.</summary>
    public bool CanUpdate(SoftwareItem item) => item.ProviderName == ProviderName && item.UpdateMethod == UpdateMethod.AppInstaller;

    public async Task<ProviderOperationResult> UpdateAsync(SoftwareItem item, UpdateRequestOptions options, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        var pm = new PackageManager();
        var package = pm.FindPackagesForUser(string.Empty, item.Id).FirstOrDefault();
        var info = package?.GetAppInstallerInfo();
        if (package is null || info is null)
        {
            return ProviderOperationResult.Fail(null, "no package found", FailureStage.Check);
        }

        progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Installing, null, "Updating via App Installer"));
        var op = pm.AddPackageByAppInstallerFileAsync(info.Uri, AddPackageByAppInstallerOptions.ForceTargetAppShutdown, pm.GetDefaultPackageVolume());
        op.Progress = (_, p) => progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Installing, p.percentage));
        var result = await op.AsTask(cancellationToken).ConfigureAwait(false);

        return result.ExtendedErrorCode is null || result.ExtendedErrorCode.HResult == 0
            ? ProviderOperationResult.Ok(result.ErrorText ?? string.Empty)
            : ProviderOperationResult.Fail(result.ExtendedErrorCode.HResult, result.ErrorText ?? string.Empty, FailureStage.Install, result.ExtendedErrorCode);
    }

    /// <summary>HKLM\SOFTWARE\Policies\Microsoft\WindowsStore: RemoveWindowsStore=1 or DisableStoreApps=1.</summary>
    internal static bool IsStoreBlockedByPolicy()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\WindowsStore");
        return key?.GetValue("RemoveWindowsStore") is int r && r == 1 || key?.GetValue("DisableStoreApps") is int d && d == 1;
    }

    private static string SafeDisplayName(Package package)
    {
        var name = SafeGet(() => package.DisplayName);
        return string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? package.Id.Name : name;
    }

    private static string? SafeGet(Func<string?> get)
    {
        try
        {
            return get();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or FileNotFoundException)
        {
            return null;
        }
    }
}
