using System.Text.RegularExpressions;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Providers.PackageManagers;

/// <summary>
/// Optional Scoop provider (per-user, no elevation). Scoop is invoked through its own "scoop" shim; app names are
/// validated against a strict pattern before being passed as arguments.
/// </summary>
public sealed partial class ScoopProvider(IProcessRunner runner, ISettingsStore settings, ILogger<ScoopProvider> logger) : ISoftwareProvider
{
    public const string ProviderName = "Scoop";

    private string? exe;

    public string Name => ProviderName;

    public SoftwareSource Source => SoftwareSource.Scoop;

    public int MergePriority => 2;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        if (!settings.Current.EnableScoop)
        {
            return Task.FromResult(false);
        }

        exe = runner.FindExecutable("scoop");
        return Task.FromResult(exe is not null);
    }

    public async Task<IReadOnlyList<SoftwareItem>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var list = await runner.RunAsync(new ProcessRequest(exe!, ["list"]), cancellationToken).ConfigureAwait(false);
        var status = await runner.RunAsync(new ProcessRequest(exe!, ["status"]), cancellationToken).ConfigureAwait(false);
        var updates = ParseTable(status.StandardOutput).ToDictionary(r => r.Name, r => r.Third, StringComparer.OrdinalIgnoreCase);

        var items = ParseTable(list.StandardOutput).Select(r =>
        {
            updates.TryGetValue(r.Name, out var latest);
            return new SoftwareItem
            {
                Id = r.Name,
                Name = r.Name,
                CurrentVersion = r.Second,
                AvailableVersion = latest,
                Source = SoftwareSource.Scoop,
                SourceDetail = "scoop",
                UpdateMethod = UpdateMethod.Scoop,
                Eligibility = latest is null ? UpdateEligibility.UpToDate : UpdateEligibility.UpdateAvailable,
                ProviderName = ProviderName,
            };
        }).ToList();

        logger.LogInformation("Scoop: {Count} apps, {Updates} outdated", items.Count, updates.Count);
        return items;
    }

    public bool CanUpdate(SoftwareItem item) => item.ProviderName == ProviderName && NameRegex().IsMatch(item.Id);

    public async Task<ProviderOperationResult> UpdateAsync(SoftwareItem item, UpdateRequestOptions options, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        if (!CanUpdate(item))
        {
            return ProviderOperationResult.Fail(null, "Invalid app name.", FailureStage.Check);
        }

        progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Installing, null, "scoop update"));
        var r = await runner.RunAsync(new ProcessRequest(exe ?? "scoop", ["update", item.Id]) { Timeout = options.Timeout }, cancellationToken).ConfigureAwait(false);
        return r.ExitCode == 0 ? ProviderOperationResult.Ok(r.CombinedOutput) : ProviderOperationResult.Fail(r.ExitCode, r.CombinedOutput, FailureStage.Install);
    }

    /// <summary>
    /// Parses Scoop's PowerShell-formatted tables ("Name Version Source ..." / "Name Installed Version Latest Version ...").
    /// Rows start after the dashed separator; the first three whitespace-separated tokens are used (names/versions contain no spaces).
    /// </summary>
    public static IEnumerable<(string Name, string Second, string Third)> ParseTable(string output)
    {
        var started = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = AnsiRegex().Replace(raw, string.Empty).TrimEnd('\r').TrimEnd();
            if (!started)
            {
                started = line.TrimStart().StartsWith("----", StringComparison.Ordinal);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var m = RowRegex().Match(line);
            if (m.Success && NameRegex().IsMatch(m.Groups[1].Value))
            {
                yield return (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
            }
        }
    }

    [GeneratedRegex(@"^\s*(\S+)\s+(\S+)\s+(\S+)")]
    private static partial Regex RowRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-]{0,99}$")]
    private static partial Regex NameRegex();

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex AnsiRegex();
}
