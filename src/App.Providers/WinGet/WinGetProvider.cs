using System.Text.RegularExpressions;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Providers.WinGet;

/// <summary>
/// Windows Package Manager provider covering the "winget" and "msstore" sources through the winget CLI
/// (structured, non-interactive invocation: --disable-interactivity, explicit --source, --exact id).
/// The COM API (Microsoft.Management.Deployment) is a documented future alternative; see docs/architecture.md.
/// </summary>
public sealed partial class WinGetProvider(IProcessRunner runner, ISettingsStore settings, ILogger<WinGetProvider> logger) : ISoftwareProvider, IIncrementalDiscoverer
{
    public const string ProviderName = "WinGet";

    private string? exe;

    public string Name => ProviderName;

    public SoftwareSource Source => SoftwareSource.WinGet;

    public int MergePriority => 0;

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        exe ??= runner.FindExecutable("winget")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        if (!File.Exists(exe))
        {
            return false;
        }

        try
        {
            var r = await runner.RunAsync(new ProcessRequest(exe, ["--version"]) { Timeout = TimeSpan.FromSeconds(30) }, cancellationToken).ConfigureAwait(false);
            return r.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public Task<IReadOnlyList<SoftwareItem>> DiscoverAsync(CancellationToken cancellationToken) =>
        DiscoverIncrementalAsync(new SyncProgress<IReadOnlyList<SoftwareItem>>(_ => { }), cancellationToken);

    public async Task<IReadOnlyList<SoftwareItem>> DiscoverIncrementalAsync(IProgress<IReadOnlyList<SoftwareItem>> partial, CancellationToken cancellationToken)
    {
        // Upgrades are what the dashboard is waiting for. Run that command first and publish it
        // before the slower full inventory (`winget list`). The two processes stay sequential:
        // winget locks its source database, so running them together mostly contends.
        var upgradeArgs = new List<string> { "upgrade", "--accept-source-agreements", "--disable-interactivity" };
        if (settings.Current.IncludeUnknownVersions)
        {
            upgradeArgs.Add("--include-unknown");
        }

        var upgrade = await RunAsync(upgradeArgs, cancellationToken).ConfigureAwait(false);
        var upgrades = WinGetOutputParser.Parse(upgrade.StandardOutput)
            .GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var early = upgrades.Values.Select(ToItem).Where(i => i is not null).Cast<SoftwareItem>().ToList();
        if (early.Count > 0)
        {
            partial.Report(early);
        }

        var list = await RunAsync(new[] { "list", "--accept-source-agreements", "--disable-interactivity" }, cancellationToken).ConfigureAwait(false);

        var items = new Dictionary<string, SoftwareItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in WinGetOutputParser.Parse(list.StandardOutput).Concat(upgrades.Values))
        {
            var item = ToItem(row, upgrades);
            if (item is not null)
            {
                items.TryAdd(item.Id, item);
            }
        }

        logger.LogInformation("WinGet: {Count} packages from sources, {Updates} upgradable", items.Count, items.Values.Count(i => i.HasUpdate));
        return items.Values.ToList();
    }

    private static SoftwareItem? ToItem(WinGetRow row) => ToItem(row, null);

    private static SoftwareItem? ToItem(WinGetRow row, IReadOnlyDictionary<string, WinGetRow>? upgrades)
    {
        // Rows without a source are ARP/MSIX entries winget could not correlate; the Registry/Appx providers own those.
        if (row.Source is null)
        {
            return null;
        }

        WinGetRow? up = null;
        if (upgrades?.TryGetValue(row.Id, out var found) == true)
        {
            up = found;
        }
        else if (row.Available is not null)
        {
            up = row;
        }
        var available = up?.Available ?? row.Available;
        var eligibility = available is null ? UpdateEligibility.UpToDate
            : (up?.RequiresExplicitTarget ?? false) ? UpdateEligibility.Pinned
            : UpdateEligibility.UpdateAvailable;

        return new SoftwareItem
        {
            Id = row.Id,
            Name = row.Name,
            CurrentVersion = row.Version,
            AvailableVersion = available,
            Source = string.Equals(row.Source, "msstore", StringComparison.OrdinalIgnoreCase) ? SoftwareSource.MicrosoftStore : SoftwareSource.WinGet,
            SourceDetail = row.Source.ToLowerInvariant(),
            UpdateMethod = UpdateMethod.WinGet,
            Eligibility = eligibility,
            ProviderName = ProviderName,
            Note = row.IdTruncated ? "winget shortened this package id; update it from a terminal with 'winget upgrade'." : null,
        };
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public bool CanUpdate(SoftwareItem item) => item.ProviderName == ProviderName && !item.Id.EndsWith('…') && SafeIdRegex().IsMatch(item.Id);

    public async Task<ProviderOperationResult> UpdateAsync(SoftwareItem item, UpdateRequestOptions options, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        if (!CanUpdate(item))
        {
            return ProviderOperationResult.Fail(null, "Invalid or truncated package id.", FailureStage.Check);
        }

        var args = new List<string>
        {
            "upgrade", "--id", item.Id, "--exact",
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity",
            options.Interactive ? "--interactive" : "--silent",
        };
        if (item.SourceDetail is "winget" or "msstore")
        {
            args.Add("--source");
            args.Add(item.SourceDetail);
        }

        var stage = FailureStage.Download;
        progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Downloading, null, "Starting winget"));

        void OnLine(string line)
        {
            if (line.Contains("hash", StringComparison.OrdinalIgnoreCase) && line.Contains("verified", StringComparison.OrdinalIgnoreCase))
            {
                stage = FailureStage.Verify;
                progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Verifying, null, "Installer hash verified"));
            }
            else if (line.Contains("Starting package install", StringComparison.OrdinalIgnoreCase) || line.Contains("Installing", StringComparison.OrdinalIgnoreCase))
            {
                stage = FailureStage.Install;
                progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Installing, null, "Installing"));
            }
            else if (stage == FailureStage.Download && WinGetOutputParser.TryParseProgress(line) is { } pct)
            {
                progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Downloading, pct, $"Downloading {pct:0}%"));
            }
        }

        var result = await RunAsync(args, cancellationToken, options.Timeout, OnLine).ConfigureAwait(false);
        var output = result.CombinedOutput;
        if (result.ExitCode == 0)
        {
            var reboot = output.Contains("restart", StringComparison.OrdinalIgnoreCase) && output.Contains("required", StringComparison.OrdinalIgnoreCase);
            return ProviderOperationResult.Ok(output, reboot);
        }

        // 0x8A150109: installed, reboot required to finish (VERIFY against winget returnCodes.md).
        if (unchecked((uint)result.ExitCode) == 0x8A150109)
        {
            return ProviderOperationResult.Ok(output, reboot: true, exitCode: result.ExitCode);
        }

        return ProviderOperationResult.Fail(result.TimedOut ? null : result.ExitCode, result.TimedOut ? "timed out" + Environment.NewLine + output : output, stage);
    }

    private Task<ProcessResult> RunAsync(IReadOnlyList<string> args, CancellationToken ct, TimeSpan? timeout = null, Action<string>? onLine = null) =>
        runner.RunAsync(new ProcessRequest(exe ?? "winget", args) { Timeout = timeout ?? TimeSpan.FromMinutes(5), OnOutputLine = onLine }, ct);

    // winget ids: Publisher.Package, Store product ids (9NBLGGH4NNS1), ARP-style ids with '+', '_' or '-'.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,127}$")]
    private static partial Regex SafeIdRegex();
}
