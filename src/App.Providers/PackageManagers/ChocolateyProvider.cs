using System.Text.RegularExpressions;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Elevation;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Providers.PackageManagers;

/// <summary>
/// Optional Chocolatey provider (only active when choco is installed and enabled in settings).
/// Discovery uses machine-readable output (-r: "id|version" / "id|current|available|pinned").
/// Upgrades need administrator rights and run through the elevated worker.
/// </summary>
public sealed partial class ChocolateyProvider(
    IProcessRunner runner,
    ISettingsStore settings,
    IElevationService elevation,
    ILogger<ChocolateyProvider> logger) : ISoftwareProvider
{
    public const string ProviderName = "Chocolatey";

    private string? exe;

    public string Name => ProviderName;

    public SoftwareSource Source => SoftwareSource.Chocolatey;

    public int MergePriority => 1;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        if (!settings.Current.EnableChocolatey)
        {
            return Task.FromResult(false);
        }

        exe = runner.FindExecutable("choco");
        return Task.FromResult(exe is not null);
    }

    public async Task<IReadOnlyList<SoftwareItem>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var versionResult = await runner.RunAsync(new ProcessRequest(exe!, ["--version"]) { Timeout = TimeSpan.FromSeconds(30) }, cancellationToken).ConfigureAwait(false);
        var isV2OrLater = Version.TryParse(versionResult.StandardOutput.Trim().Split('-')[0], out var v) && v.Major >= 2;

        // Chocolatey v1 'list' queries the remote feed unless --local-only is passed; v2 lists local packages only.
        string[] listArgs = isV2OrLater ? ["list", "-r"] : ["list", "--local-only", "-r"];
        var installed = await runner.RunAsync(new ProcessRequest(exe!, listArgs), cancellationToken).ConfigureAwait(false);
        var outdated = await runner.RunAsync(new ProcessRequest(exe!, ["outdated", "-r", "--ignore-unfound"]), cancellationToken).ConfigureAwait(false);

        var updates = ParseOutdated(outdated.StandardOutput).ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);
        var items = ParseList(installed.StandardOutput).Select(p =>
        {
            updates.TryGetValue(p.Id, out var up);
            return new SoftwareItem
            {
                Id = p.Id,
                Name = p.Id,
                CurrentVersion = p.Version,
                AvailableVersion = up?.Available,
                Source = SoftwareSource.Chocolatey,
                SourceDetail = "choco",
                UpdateMethod = UpdateMethod.Chocolatey,
                Eligibility = up is null ? UpdateEligibility.UpToDate : up.Pinned ? UpdateEligibility.Pinned : UpdateEligibility.UpdateAvailable,
                ProviderName = ProviderName,
                IsMachineScope = true,
            };
        }).ToList();

        logger.LogInformation("Chocolatey: {Count} packages, {Updates} outdated", items.Count, updates.Count);
        return items;
    }

    public bool CanUpdate(SoftwareItem item) => item.ProviderName == ProviderName && ChocolateyIds.IsValid(item.Id);

    public async Task<ProviderOperationResult> UpdateAsync(SoftwareItem item, UpdateRequestOptions options, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Installing, null, "Waiting for administrator approval"));
        var result = await elevation.RunAsync(
            new ElevatedTaskRequest { Operation = ElevatedOperation.ChocolateyUpgrade, Arguments = [item.Id], DryRun = options.DryRun },
            cancellationToken).ConfigureAwait(false);

        return result.Success
            ? ProviderOperationResult.Ok(result.Output ?? string.Empty, result.RebootRequired, result.ExitCode)
            : ProviderOperationResult.Fail(result.ExitCode, string.Concat(result.Output, Environment.NewLine, result.Error), FailureStage.Install);
    }

    public static IEnumerable<(string Id, string Version)> ParseList(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('|'))
            .Where(p => p.Length >= 2 && ChocolateyIds.IsValid(p[0]))
            .Select(p => (p[0], p[1]));

    public static IEnumerable<ChocoOutdated> ParseOutdated(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('|'))
            .Where(p => p.Length >= 3 && ChocolateyIds.IsValid(p[0]))
            .Select(p => new ChocoOutdated(p[0], p[1], p[2], p.Length > 3 && bool.TryParse(p[3], out var pinned) && pinned));

    public sealed record ChocoOutdated(string Id, string Current, string Available, bool Pinned);
}

public static partial class ChocolateyIds
{
    public static bool IsValid(string id) => IdRegex().IsMatch(id);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-]{0,99}$")]
    private static partial Regex IdRegex();
}

/// <summary>Elevated worker side of Chocolatey upgrades. Accepts exactly one validated package id.</summary>
public sealed class ChocolateyUpgradeHandler(IProcessRunner runner, ILogger<ChocolateyUpgradeHandler> logger) : IElevatedTaskHandler
{
    public ElevatedOperation Operation => ElevatedOperation.ChocolateyUpgrade;

    public async Task<ElevatedTaskResult> ExecuteAsync(ElevatedTaskRequest request, CancellationToken cancellationToken)
    {
        if (request.Arguments.Count != 1 || !ChocolateyIds.IsValid(request.Arguments[0]))
        {
            throw new ArgumentException("A single valid Chocolatey package id is required.");
        }

        var id = request.Arguments[0];
        if (request.DryRun)
        {
            return new ElevatedTaskResult { Success = true, Output = $"[dry-run] choco upgrade {id}" };
        }

        var choco = runner.FindExecutable("choco") ?? throw new ArgumentException("Chocolatey is not installed.");
        var r = await runner.RunAsync(new ProcessRequest(choco, ["upgrade", id, "-y", "--no-progress", "-r"]) { Timeout = TimeSpan.FromMinutes(30) }, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("choco upgrade {Id} exited {Code}", id, r.ExitCode);

        // 3010 / 1641 = success, restart required (MSI convention used by Chocolatey).
        var reboot = r.ExitCode is 3010 or 1641;
        return new ElevatedTaskResult { Success = r.ExitCode == 0 || reboot, ExitCode = r.ExitCode, RebootRequired = reboot, Output = r.CombinedOutput };
    }
}
