using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Logging;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Orchestration;
using AutoUpdater.Core.Settings;
using AutoUpdater.UI.Helpers;
using AutoUpdater.UI.ViewModels;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.UI.Services;

/// <summary>Runs the full scan (profile, hardware, apps, drivers, BIOS) off the UI thread and publishes results into <see cref="AppState"/>.</summary>
public sealed class ScanCoordinator(
    AppState state,
    IDeviceProfileDetector detector,
    IHardwareInventoryService inventory,
    SoftwareUpdateOrchestrator software,
    IDriverProvider drivers,
    IBiosAdvisor bios,
    IPowerStatusService power,
    IWindowsUpdateStatusService windowsUpdate,
    IFailureDiagnosticEngine diagnostics,
    SecurityCoordinator security,
    AppPaths paths,
    ILogger<ScanCoordinator> logger) : IDisposable
{
    private CancellationTokenSource? cts;
    private int iconGeneration;

    public void Dispose() => cts?.Dispose();

    public async Task DetectProfileAsync(bool force = false)
    {
        if (state.Profile is null || force)
        {
            state.Profile = await Task.Run(() => detector.DetectAsync(CancellationToken.None)).ConfigureAwait(true);
        }

        state.Power = power.GetPowerState();
    }

    /// <summary>Paints the previous scan before a live one starts, so launch is not a blank dashboard.</summary>
    public void LoadCachedScan()
    {
        var cached = ScanCache.TryLoad(paths.ScanCachePath);
        if (cached is null)
        {
            return;
        }

        state.Software = cached.Software;
        state.Drivers = cached.Drivers;
        state.WindowsUpdate = cached.WindowsUpdate;
        state.LastScan = cached.ScannedAt;
        state.AppsStageText = "Saved scan";
        state.DriversStageText = "Saved scan";
        state.HardwareStageText = "Waiting for this session";
        state.WindowsUpdateStageText = cached.WindowsUpdate is null ? "Saved scan had no Windows Update status" : "Saved scan";
        RebuildRows();
    }

    public async Task ScanAllAsync()
    {
        if (state.IsBusy)
        {
            return;
        }

        cts?.Dispose();
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        var scanCompleted = false;
        state.IsScanning = true;
        try
        {
            state.BusyText = "Detecting device…";
            await DetectProfileAsync().ConfigureAwait(true);
            var profile = state.Profile!;

            state.BusyText = "Scanning…";
            state.AppsStageText = "Checking package sources…";
            state.DriversStageText = "Reading devices and Windows Update drivers…";
            state.HardwareStageText = "Reading hardware…";
            // The software Windows Update search waits until the driver search finishes.
            // Windows Update runs one search at a time, so starting both together only slows both.
            state.WindowsUpdateStageText = "Starts after the driver search";

            var progress = new Progress<SoftwareScanResult>(partial =>
            {
                // A saved scan is a full list. Ignore earlier chunks that would replace it with less.
                if (state.Software is { Items.Count: > 0 } shown && partial.Items.Count < shown.Items.Count)
                {
                    var reading = partial.Providers.Any(p => p.Message == IIncrementalDiscoverer.StillReadingMessage);
                    if (reading)
                    {
                        state.AppsStageText = $"Found {partial.UpdatesAvailable} updates so far · reading the full list";
                    }

                    return;
                }

                state.Software = partial;
                var stillReading = partial.Providers.Any(p => p.Message == IIncrementalDiscoverer.StillReadingMessage);
                state.AppsStageText = stillReading
                    ? $"Found {partial.UpdatesAvailable} updates so far · reading the full list"
                    : $"{partial.UpdatesAvailable} updates · {partial.Items.Count} apps";
                RebuildAppRows(loadIcons: !stillReading);
            });

            var invTask = Task.Run(() => inventory.CollectAsync(ct), ct);
            var swTask = Task.Run(() => software.ScanAsync(ct, progress), ct);
            var drvTask = Task.Run(() => drivers.ScanAsync(profile.Profile, ct), ct);

            // Each continuation publishes as soon as that task finishes, so a fast inventory
            // or driver search is not held back by winget.
            async Task PublishInventoryAsync()
            {
                var inventoryResult = await Safe(invTask, "hardware inventory").ConfigureAwait(true);
                if (inventoryResult is not null)
                {
                    state.Inventory = inventoryResult;
                    state.Bios = bios.Advise(inventoryResult, profile);
                    state.HardwareStageText = "Ready";
                    UpdateHealth();
                }
                else
                {
                    state.HardwareStageText = "Hardware inventory failed";
                }
            }

            async Task PublishSoftwareAsync()
            {
                var softwareResult = await Safe(swTask, "software scan").ConfigureAwait(true);
                if (softwareResult is not null)
                {
                    state.Software = softwareResult;
                    state.AppsStageText = $"{softwareResult.UpdatesAvailable} updates · {softwareResult.Items.Count} apps";
                    RebuildAppRows();
                }
                else if (state.Software is null)
                {
                    state.AppsStageText = "App scan failed";
                }
            }

            async Task PublishDriversAsync()
            {
                var driverResult = await Safe(drvTask, "driver scan").ConfigureAwait(true);
                if (driverResult is not null)
                {
                    state.Drivers = driverResult;
                    state.DriversStageText = driverResult.WindowsUpdateMessage
                        ?? $"{driverResult.UpdatesAvailable} updates · {driverResult.Drivers.Count} devices";
                    RebuildDriverRows();
                }
                else if (state.Drivers is null)
                {
                    state.DriversStageText = "Driver scan failed";
                }
            }

            await Task.WhenAll(PublishInventoryAsync(), PublishSoftwareAsync(), PublishDriversAsync()).ConfigureAwait(true);

            state.WindowsUpdateStageText = "Checking Windows Update…";
            state.BusyText = "Checking Windows Update…";
            var windowsUpdateResult = await Safe(Task.Run(() => windowsUpdate.GetStatusAsync(ct), ct), "Windows Update status").ConfigureAwait(true);
            if (windowsUpdateResult is not null)
            {
                state.WindowsUpdate = windowsUpdateResult;
                state.WindowsUpdateStageText = windowsUpdateResult.Error
                    ?? (windowsUpdateResult.PendingCount == 0 ? "No pending software updates" : $"{windowsUpdateResult.PendingCount} pending");
            }
            else
            {
                state.WindowsUpdateStageText = "Windows Update status failed";
            }

            state.LastScan = DateTimeOffset.Now;
            if (state.Software is not null && state.Drivers is not null)
            {
                ScanCache.Save(paths.ScanCachePath, state.LastScan.Value, state.Software, state.Drivers, state.WindowsUpdate);
            }

            scanCompleted = state.Software is not null;
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("Scan cancelled");
        }
        finally
        {
            state.IsScanning = false;
            state.BusyText = string.Empty;
        }

        // The security check reuses the fresh inventory; it runs in the background and may take minutes (NVD rate limits).
        if (scanCompleted)
        {
            _ = security.RunIfEnabledAsync();
        }
    }

    public void Cancel()
    {
        cts?.Cancel();
        security.Cancel();
    }

    public void RebuildRows()
    {
        RebuildAppRows();
        RebuildDriverRows();
    }

    private void RebuildAppRows(bool loadIcons = true)
    {
        state.AppRows.Clear();
        foreach (var item in state.Software?.Items ?? [])
        {
            state.AppRows.Add(new UpdateRowViewModel(item, state.Software));
        }

        UpdateHealth();
        state.RaiseRowsRebuilt();
        if (loadIcons)
        {
            StartIconLoad();
        }
    }

    private void RebuildDriverRows()
    {
        state.DriverRows.Clear();
        foreach (var d in state.Drivers?.Drivers ?? [])
        {
            var row = new UpdateRowViewModel(d, state.Drivers);

            // Explain entries for absent hardware immediately, so users can tell stale data from real devices.
            if (d.UpdateId is not null && d.Presence != DevicePresence.Present)
            {
                row.Diagnosis = diagnostics.Diagnose(new FailureContext
                {
                    Kind = FailureItemKind.Driver,
                    ItemName = d.DeviceName,
                    DeviceClass = d.DeviceClass,
                    Source = "Windows Update",
                    Stage = FailureStage.Check,
                    Output = d.Presence == DevicePresence.NotConnected ? "device is not connected" : "no matching device",
                });
            }

            state.DriverRows.Add(row);
        }

        UpdateHealth();
        state.RaiseRowsRebuilt();
    }

    private void UpdateHealth()
    {
        var (score, notes) = HealthScore.Calculate(state.Inventory, state.Software?.UpdatesAvailable ?? 0, state.Drivers?.UpdatesAvailable ?? 0, state.Drivers?.Problems ?? 0);
        state.HealthScore = score;
        state.HealthNotes = notes;
        state.RebootRequired |= state.Inventory?.PendingReboot == true;
    }

    private void StartIconLoad()
    {
        var generation = ++iconGeneration;
        var rows = state.AppRows.Where(r => !string.IsNullOrWhiteSpace(r.IconPath)).ToList();
        if (rows.Count == 0)
        {
            return;
        }

        _ = LoadIconsAsync(rows, generation);
    }

    private async Task LoadIconsAsync(IReadOnlyList<UpdateRowViewModel> rows, int generation)
    {
        var decoded = new System.Collections.Concurrent.ConcurrentBag<(UpdateRowViewModel Row, byte[] Png)>();
        await Task.Run(() =>
        {
            Parallel.ForEach(rows, new ParallelOptions { MaxDegreeOfParallelism = 4 }, row =>
            {
                if (generation != iconGeneration)
                {
                    return;
                }

                var png = AppIconLoader.TryGetPng(row.IconPath);
                if (png is not null)
                {
                    decoded.Add((row, png));
                }
            });
        }).ConfigureAwait(true);

        if (generation != iconGeneration)
        {
            return;
        }

        foreach (var (row, png) in decoded)
        {
            row.Icon = await AppIconLoader.ToImageAsync(png).ConfigureAwait(true);
        }
    }

    private async Task<T?> Safe<T>(Task<T> task, string what)
        where T : class
    {
        try
        {
            return await task.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{What} failed", what);
            return null;
        }
    }
}

/// <summary>Executes app/driver updates and maps progress + results back onto the shared rows.</summary>
public sealed class UpdateCoordinator(
    AppState state,
    SoftwareUpdateOrchestrator orchestrator,
    DriverUpdateCoordinator drivers,
    IFailureDiagnosticEngine diagnostics,
    ISettingsStore settings,
    ILogger<UpdateCoordinator> logger) : IDisposable
{
    // Installers must run one at a time, so requests wait their turn here instead of being dropped.
    private readonly SemaphoreSlim gate = new(1, 1);
    private CancellationTokenSource? cts;
    private int pendingBatches;

    public void Dispose()
    {
        cts?.Dispose();
        gate.Dispose();
    }

    /// <summary>True while any update batch is running or waiting in the queue.</summary>
    public bool IsRunning => pendingBatches > 0;

    /// <summary>Cancels the running update and everything queued behind it.</summary>
    public void Cancel() => cts?.Cancel();

    public async Task UpdateAppsAsync(IReadOnlyList<UpdateRowViewModel> rows, bool interactive = false)
    {
        // Rows already queued or updating are skipped so a second click never installs twice.
        var targets = rows.Where(r => r.Software is not null && !r.IsInFlight).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        await RunQueuedAsync(targets, async ct =>
        {
            var progress = new Progress<UpdateProgress>(OnProgress);
            var results = await Task.Run(() => orchestrator.UpdateAsync(targets.Select(t => t.Software!), progress, ct, interactive), ct).ConfigureAwait(true);
            Apply(results);
        }).ConfigureAwait(true);
    }

    public async Task InstallDriversAsync(IReadOnlyList<UpdateRowViewModel> rows, bool createRestorePoint)
    {
        var targets = rows.Where(r => r.Driver is { UpdateId: not null } && !r.IsInFlight).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        await RunQueuedAsync(targets, async ct =>
        {
            var progress = new Progress<UpdateProgress>(OnProgress);
            var result = await Task.Run(() => drivers.InstallAsync(targets.Select(t => t.Driver!).ToList(), state.CurrentProfile, createRestorePoint, progress, ct), ct).ConfigureAwait(true);
            Apply(result.Items);
            state.RebootRequired |= result.RebootRequired;
        }).ConfigureAwait(true);
    }

    /// <summary>Fills a manual-update diagnosis for rows without a package manager (Registry, portable, Store-only).</summary>
    public void ExplainManual(UpdateRowViewModel row)
    {
        if (row.Software is { } item)
        {
            row.Diagnosis = diagnostics.Diagnose(SoftwareUpdateOrchestrator.ToContext(item,
                ProviderOperationResult.Fail(null, SoftwareUpdateOrchestrator.NoSilentPackageMarker, FailureStage.Check)));
        }
        else if (row.Driver is { } d)
        {
            row.Diagnosis = diagnostics.Diagnose(new FailureContext
            {
                Kind = FailureItemKind.Driver,
                ItemName = d.DeviceName,
                DeviceClass = d.DeviceClass,
                Source = "Windows Update",
                Stage = FailureStage.Check,
                Output = d.ProblemCode is { } code ? $"Device reports problem code {code}" : null,
            });
        }
    }

    /// <summary>Plain-text, redacted diagnostics for the "Copy diagnostics" button.</summary>
    public static string BuildDiagnosticsText(UpdateRowViewModel row)
    {
        var d = row.Diagnosis;
        var lines = new List<string>
        {
            $"Item: {row.Name} ({row.Badge})",
            $"Version: {row.VersionText}",
            $"Status: {row.StatusText}",
        };
        if (d is not null)
        {
            lines.Add($"Category: {d.Category} (stage {d.Stage}, transient={d.IsTransient})");
            if (d.CodeDisplay is not null)
            {
                lines.Add($"Code: {d.CodeDisplay}");
            }

            lines.Add($"Reason: {d.Title}");
            lines.Add(d.Explanation);
            lines.AddRange(d.Steps.Select((s, i) => $"{i + 1}. {s}"));
        }

        return LogRedactor.ForCurrentUser().Redact(string.Join(Environment.NewLine, lines));
    }

    /// <summary>
    /// Marks the rows "Queued", waits for any running batch to finish, then runs this one. All batches share one
    /// cancellation token, so Cancel stops the running update and clears the queue. Runs on the UI thread.
    /// </summary>
    private async Task RunQueuedAsync(IReadOnlyList<UpdateRowViewModel> targets, Func<CancellationToken, Task> work)
    {
        if (cts is null || cts.IsCancellationRequested)
        {
            cts?.Dispose();
            cts = new CancellationTokenSource();
        }

        var token = cts.Token;
        foreach (var row in targets)
        {
            row.State = RowState.Queued;
            row.Percent = null;
            row.StatusText = "Queued";
        }

        pendingBatches++;
        state.IsUpdating = true;
        RefreshBusyText();
        await gate.WaitAsync().ConfigureAwait(true);
        try
        {
            token.ThrowIfCancellationRequested();
            await work(token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("Update batch cancelled");
        }
        finally
        {
            // Anything this batch did not get to (cancelled while queued or mid-run) must not stay "Queued" forever.
            foreach (var row in targets.Where(r => r.IsInFlight))
            {
                row.State = RowState.Skipped;
                row.StatusText = "Cancelled";
            }

            gate.Release();
            pendingBatches--;
            state.IsUpdating = pendingBatches > 0;
            RefreshBusyText();
        }
    }

    private void RefreshBusyText()
    {
        state.BusyText = pendingBatches == 0 ? string.Empty
            : settings.Current.DryRun ? "Dry-run: simulating updates…"
            : pendingBatches > 1 ? $"Updating… ({pendingBatches - 1} more queued)"
            : "Updating…";
    }

    private void OnProgress(UpdateProgress p)
    {
        var row = state.FindRow(p.ItemKey);
        if (row is null)
        {
            return;
        }

        row.State = p.Stage switch
        {
            UpdateStage.Completed => RowState.Done,
            UpdateStage.Failed => RowState.Failed,
            UpdateStage.Cancelled => RowState.Skipped,
            UpdateStage.Queued => RowState.Queued,
            _ => RowState.Working,
        };
        row.Percent = p.Percent;
        row.StatusText = p.Message ?? p.Stage.ToString();
    }

    private void Apply(IEnumerable<UpdateResult> results)
    {
        foreach (var r in results)
        {
            var row = state.FindRow(r.ItemKey);
            if (row is null)
            {
                continue;
            }

            row.Diagnosis = r.Diagnosis;
            (row.State, row.StatusText) = r.Outcome switch
            {
                UpdateOutcome.Succeeded => (RowState.Done, "Updated"),
                UpdateOutcome.SucceededRebootRequired => (RowState.Done, "Updated · restart required"),
                UpdateOutcome.DryRun => (RowState.Done, "Dry-run OK"),
                UpdateOutcome.Cancelled => (RowState.Skipped, "Cancelled"),
                UpdateOutcome.Skipped when r.Diagnosis is not null => (RowState.Manual, r.Diagnosis.Title),
                UpdateOutcome.Skipped => (RowState.Skipped, r.Message ?? "Skipped"),
                _ => (RowState.Failed, r.Diagnosis?.Title ?? "Failed"),
            };
            if (r.Outcome == UpdateOutcome.SucceededRebootRequired)
            {
                state.RebootRequired = true;
            }
        }
    }
}
