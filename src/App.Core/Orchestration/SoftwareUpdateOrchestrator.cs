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

    public Task<SoftwareScanResult> ScanAsync(CancellationToken cancellationToken) =>
        ScanAsync(cancellationToken, partial: null);

    /// <summary>
    /// Discovers every provider in parallel. <paramref name="partial"/> is raised as soon as any provider
    /// has something to show, so the UI can list registry and winget upgrades before the slowest source returns.
    /// </summary>
    public async Task<SoftwareScanResult> ScanAsync(CancellationToken cancellationToken, IProgress<SoftwareScanResult>? partial)
    {
        var settings = settingsStore.Current;
        var gate = new object();
        var current = new Dictionary<string, (IReadOnlyList<SoftwareItem> Items, ProviderStatus Status, int Priority)>(StringComparer.Ordinal);

        void Publish(ISoftwareProvider provider, IReadOnlyList<SoftwareItem> items, ProviderStatus status)
        {
            SoftwareScanResult snapshot;
            lock (gate)
            {
                current[provider.Name] = (items, status, provider.MergePriority);
                snapshot = Build(current.Values, settings);
            }

            partial?.Report(snapshot);
        }

        var tasks = providers.Select(p => DiscoverOneAsync(p, Publish, cancellationToken)).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        lock (gate)
        {
            foreach (var result in results)
            {
                // A later failure should not throw away a partial list this provider already published.
                if (result.Items.Count == 0
                    && current.TryGetValue(result.Provider.Name, out var kept)
                    && kept.Items.Count > 0
                    && result.Status.Diagnosis is not null)
                {
                    current[result.Provider.Name] = (kept.Items, result.Status with { Message = result.Status.Message }, result.Provider.MergePriority);
                    continue;
                }

                current[result.Provider.Name] = (result.Items, result.Status, result.Provider.MergePriority);
            }
        }

        var final = Build(current.Values, settings);
        logger.LogInformation("Scan complete: {Count} apps, {Updates} updates", final.Items.Count, final.UpdatesAvailable);
        return final;
    }

    private static SoftwareScanResult Build(
        IEnumerable<(IReadOnlyList<SoftwareItem> Items, ProviderStatus Status, int Priority)> sources,
        AppSettings settings)
    {
        var list = sources.ToList();
        var merged = SoftwareCatalogMerger.Merge(list.SelectMany(r => r.Items.Select(i => (i, r.Priority))), settings);
        return new SoftwareScanResult(merged, list.Select(r => r.Status).ToList(), DateTimeOffset.Now);
    }

    private async Task<(ISoftwareProvider Provider, IReadOnlyList<SoftwareItem> Items, ProviderStatus Status)> DiscoverOneAsync(
        ISoftwareProvider provider,
        Action<ISoftwareProvider, IReadOnlyList<SoftwareItem>, ProviderStatus> publish,
        CancellationToken ct)
    {
        try
        {
            if (!await provider.IsAvailableAsync(ct).ConfigureAwait(false))
            {
                var missing = new ProviderStatus(provider.Name, false, 0, "Not installed or disabled");
                publish(provider, [], missing);
                return (provider, [], missing);
            }

            IReadOnlyList<SoftwareItem> items;
            if (provider is IIncrementalDiscoverer incremental)
            {
                items = await incremental.DiscoverIncrementalAsync(
                    new SyncProgress<IReadOnlyList<SoftwareItem>>(chunk => publish(
                        provider,
                        chunk,
                        new ProviderStatus(provider.Name, true, chunk.Count, IIncrementalDiscoverer.StillReadingMessage))),
                    ct).ConfigureAwait(false);
            }
            else
            {
                items = await provider.DiscoverAsync(ct).ConfigureAwait(false);
            }

            var status = new ProviderStatus(provider.Name, true, items.Count, null);
            publish(provider, items, status);
            return (provider, items, status);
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
            var failed = new ProviderStatus(provider.Name, true, 0, diagnosis.Title) { Diagnosis = diagnosis };
            return (provider, [], failed);
        }
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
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
