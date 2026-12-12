using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace AutoUpdater.Providers.Windows;

/// <summary>
/// Reads "Programs and Features" uninstall entries from HKLM (64-bit and 32-bit views) and HKCU.
/// These entries have no update feed: they are inventory + manual update guidance, and are merged with
/// winget/Chocolatey/Scoop results when the same app is also managed there.
/// </summary>
public sealed class RegistryProvider(ILogger<RegistryProvider> logger) : ISoftwareProvider
{
    public const string ProviderName = "Registry";
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public string Name => ProviderName;

    public SoftwareSource Source => SoftwareSource.Registry;

    public int MergePriority => 9;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(OperatingSystem.IsWindows());

    public Task<IReadOnlyList<SoftwareItem>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var items = new Dictionary<string, SoftwareItem>(StringComparer.OrdinalIgnoreCase);
        Read(RegistryHive.LocalMachine, RegistryView.Registry64, machine: true, items);
        Read(RegistryHive.LocalMachine, RegistryView.Registry32, machine: true, items);
        Read(RegistryHive.CurrentUser, RegistryView.Default, machine: false, items);
        logger.LogInformation("Registry: {Count} uninstall entries", items.Count);
        return Task.FromResult<IReadOnlyList<SoftwareItem>>(items.Values.ToList());
    }

    public bool CanUpdate(SoftwareItem item) => false;

    public Task<ProviderOperationResult> UpdateAsync(SoftwareItem item, UpdateRequestOptions options, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken) =>
        Task.FromResult(ProviderOperationResult.Fail(null, Core.Orchestration.SoftwareUpdateOrchestrator.NoSilentPackageMarker, FailureStage.Check));

    private void Read(RegistryHive hive, RegistryView view, bool machine, Dictionary<string, SoftwareItem> into)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = root.OpenSubKey(UninstallPath);
            if (uninstall is null)
            {
                return;
            }

            foreach (var keyName in uninstall.GetSubKeyNames())
            {
                using var key = uninstall.OpenSubKey(keyName);
                var item = key is null ? null : ToItem(keyName, key, machine);
                if (item is not null)
                {
                    into.TryAdd($"{hive}:{keyName}", item);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            logger.LogWarning(ex, "Could not read {Hive} {View}", hive, view);
        }
    }

    /// <summary>Filters out components, patches and entries without a display name.</summary>
    internal static SoftwareItem? ToItem(string keyName, RegistryKey key, bool machine)
    {
        var name = key.GetValue("DisplayName") as string;
        if (string.IsNullOrWhiteSpace(name) ||
            key.GetValue("SystemComponent") is int sc && sc == 1 ||
            key.GetValue("ParentKeyName") is string ||
            key.GetValue("ReleaseType") is string rt && (rt.Contains("Update", StringComparison.OrdinalIgnoreCase) || rt.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var homepage = FirstWebUrl(key.GetValue("URLUpdateInfo") as string, key.GetValue("URLInfoAbout") as string, key.GetValue("HelpLink") as string);
        return new SoftwareItem
        {
            Id = keyName,
            Name = name.Trim(),
            Publisher = (key.GetValue("Publisher") as string)?.Trim(),
            CurrentVersion = (key.GetValue("DisplayVersion") as string)?.Trim(),
            Source = SoftwareSource.Registry,
            UpdateMethod = UpdateMethod.Manual,
            Eligibility = UpdateEligibility.Unknown,
            ProviderName = ProviderName,
            InstallLocation = key.GetValue("InstallLocation") as string,
            Homepage = homepage,
            IconPath = (key.GetValue("DisplayIcon") as string)?.Trim(),
            IsMachineScope = machine,
        };
    }

    private static string? FirstWebUrl(params string?[] candidates) =>
        candidates.FirstOrDefault(u => u is not null && Uri.TryCreate(u.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")?.Trim();
}
