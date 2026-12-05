using System.Diagnostics;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Execution;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Core.Orchestration;

/// <summary>
/// Coordinates every <see cref="ISoftwareProvider"/>: parallel discovery, merge, then selective or batch updates
/// with cancellation, live progress, exit-code capture, automatic retry of transient failures, exclusion/pin
/// handling, dry-run, and a <see cref="FailureDiagnosis"/> for every failure.
/// </summary>
public sealed class SoftwareUpdateOrchestrator(
    IEnumerable<ISoftwareProvider> providers,
    IFailureDiagnosticEngine diagnostics,
    ISettingsStore settingsStore,
    ILogger<SoftwareUpdateOrchestrator> logger,
    Func<int, RetryPolicy>? retryFactory = null)
{
    /// <summary>Output marker the diagnostic engine maps to <see cref="FailureCategory.NoSilentPackage"/>.</summary>
    public const string NoSilentPackageMarker = "no silent package available";

    private readonly IReadOnlyList<ISoftwareProvider> providers = providers.ToList();
    private readonly Func<int, RetryPolicy> retryFactory = retryFactory ?? (max => new RetryPolicy(max));

    public IReadOnlyList<ISoftwareProvider> Providers => providers;

    public async Task<SoftwareScanResult> ScanAsync(CancellationToken cancellationToken)
    {
        var settings = settingsStore.Current;
        var tasks = providers.Select(p => DiscoverOneAsync(p, cancellationToken)).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var merged = SoftwareCatalogMerger.Merge(results.SelectMany(r => r.Items.Select(i => (i, r.Provider.MergePriority))), settings);
        var statuses = results.Select(r => r.Status).ToList();
        logger.LogInformation("Scan complete: {Count} apps, {Updates} updates", merged.Count, merged.Count(i => i.HasUpdate));
        return new SoftwareScanResult(merged, statuses, DateTimeOffset.Now);
    }

    private async Task<(ISoftwareProvider Provider, IReadOnlyList<SoftwareItem> Items, ProviderStatus Status)> DiscoverOneAsync(
        ISoftwareProvider provider, CancellationToken ct)
    {
        try
        {
            if (!await provider.IsAvailableAsync(ct).ConfigureAwait(false))
            {
                return (provider, [], new ProviderStatus(provider.Name, false, 0, "Not installed or disabled"));
            }

            var items = await provider.DiscoverAsync(ct).ConfigureAwait(false);
            return (provider, items, new ProviderStatus(provider.Name, true, items.Count, null));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Provider {Provider} failed during discovery", provider.Name);
            var diagnosis = diagnostics.Diagnose(new FailureContext
            {
                Kind = FailureItemKind.Provider,
                ItemName = provider.Name,
                Source = provider.Name,
                Stage = FailureStage.Check,
                Exception = ex,
            });
            return (provider, [], new ProviderStatus(provider.Name, true, 0, diagnosis.Title) { Diagnosis = diagnosis });
        }
    }

    /// <summary>Updates the given items sequentially (installers rarely tolerate parallel runs).</summary>
    public async Task<IReadOnlyList<UpdateResult>> UpdateAsync(
        IEnumerable<SoftwareItem> items,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken,
        bool interactive = false)
    {
        var settings = settingsStore.Current;
        var results = new List<UpdateResult>();
        var queue = items.ToList();
        foreach (var item in queue)
        {
            progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Queued));
        }

        foreach (var item in queue)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                results.Add(new UpdateResult(item.Key, item.Name, UpdateOutcome.Cancelled));
                progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Cancelled));
                continue;
            }

            results.Add(await UpdateOneAsync(item, settings, interactive, progress, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    private async Task<UpdateResult> UpdateOneAsync(SoftwareItem item, AppSettings settings, bool interactive, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        if (settings.IsExcluded(item) || settings.IsPinned(item))
        {
            progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Completed, null, "Skipped (excluded or pinned)"));
            return new UpdateResult(item.Key, item.Name, UpdateOutcome.Skipped) { Message = "Excluded or pinned by user." };
        }

        var provider = providers.FirstOrDefault(p => p.Name == item.ProviderName);
        if (provider is null || !provider.CanUpdate(item))
        {
            // Registry/portable apps have no package manager behind them: explain and give manual steps.
            var manual = diagnostics.Diagnose(ToContext(item, ProviderOperationResult.Fail(null, NoSilentPackageMarker, FailureStage.Check)));
            progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Failed, null, manual.Title));
            return new UpdateResult(item.Key, item.Name, UpdateOutcome.Skipped) { Diagnosis = manual, Message = manual.Title };
        }

        var options = new UpdateRequestOptions { DryRun = settings.DryRun, Interactive = interactive };
        var stopwatch = Stopwatch.StartNew();

        if (settings.DryRun)
        {
            logger.LogInformation("[dry-run] Would update {Item} via {Provider} ({From} -> {To})", item.Name, provider.Name, item.CurrentVersion, item.AvailableVersion);
            progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Completed, 100, "Dry-run: no changes made"));
            return new UpdateResult(item.Key, item.Name, UpdateOutcome.DryRun) { Attempts = 0, Message = "Dry-run: no changes made." };
        }

        FailureDiagnosis? lastDiagnosis = null;
        var retry = retryFactory(Math.Max(1, settings.MaxRetries));
        try
        {
            var (result, attempts) = await retry.ExecuteAsync(
                async (attempt, token) =>
                {
                    var r = await provider.UpdateAsync(item, options, progress, token).ConfigureAwait(false);
                    lastDiagnosis = r.Success ? null : diagnostics.Diagnose(ToContext(item, r));
                    return r;
                },
                r => !r.Success && lastDiagnosis?.IsTransient == true,
                (attempt, wait) =>
                {
                    logger.LogWarning("Retrying {Item} (attempt {Attempt}) in {Wait}s: {Reason}", item.Name, attempt, wait.TotalSeconds, lastDiagnosis?.Title);
                    progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Retrying, null, $"Retrying (attempt {attempt}) – {lastDiagnosis?.Title}"));
                },
                ct).ConfigureAwait(false);

            stopwatch.Stop();
            if (result.Success)
            {
                var outcome = result.RebootRequired ? UpdateOutcome.SucceededRebootRequired : UpdateOutcome.Succeeded;
                progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Completed, 100, result.RebootRequired ? "Updated – restart required" : "Updated"));
                logger.LogInformation("Updated {Item} in {Seconds:0.0}s", item.Name, stopwatch.Elapsed.TotalSeconds);
                return new UpdateResult(item.Key, item.Name, outcome) { ExitCode = result.ExitCode, Attempts = attempts, Duration = stopwatch.Elapsed };
            }

            var diagnosis = lastDiagnosis ?? diagnostics.Diagnose(ToContext(item, result));
            logger.LogError("Update failed for {Item}: {Category} exit={Exit}", item.Name, diagnosis.Category, result.ExitCode);
            progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Failed, null, diagnosis.Title));
            return new UpdateResult(item.Key, item.Name, UpdateOutcome.Failed)
            {
                ExitCode = result.ExitCode,
                Attempts = attempts,
                Duration = stopwatch.Elapsed,
                Diagnosis = diagnosis,
                Message = diagnosis.Title,
            };
        }
        catch (OperationCanceledException)
        {
            progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Cancelled));
            return new UpdateResult(item.Key, item.Name, UpdateOutcome.Cancelled) { Duration = stopwatch.Elapsed };
        }
        catch (Exception ex)
        {
            var diagnosis = diagnostics.Diagnose(ToContext(item, ProviderOperationResult.Fail(null, ex.Message, FailureStage.Install, ex)));
            logger.LogError(ex, "Unexpected failure updating {Item}", item.Name);
            progress?.Report(new UpdateProgress(item.Key, item.Name, UpdateStage.Failed, null, diagnosis.Title));
            return new UpdateResult(item.Key, item.Name, UpdateOutcome.Failed) { Diagnosis = diagnosis, Message = diagnosis.Title };
        }
    }

    public static FailureContext ToContext(SoftwareItem item, ProviderOperationResult r) => new()
    {
        Kind = FailureItemKind.Application,
        ItemName = item.Name,
        ItemId = item.Id,
        Source = item.SourceBadge,
        Publisher = item.Publisher,
        Homepage = item.Homepage,
        Stage = r.Stage,
        ExitCode = r.ExitCode,
        Output = r.Output,
        Exception = r.Exception,
    };
}
