using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Core.Orchestration;

/// <summary>
/// Safe driver-update workflow: profile power gate → optional System Restore point → install (elevated) →
/// reboot-required detection. Returns a diagnosis instead of throwing when a step is blocked.
/// </summary>
public sealed class DriverUpdateCoordinator(
    IDriverProvider drivers,
    IRestorePointService restorePoints,
    IPowerStatusService power,
    IFailureDiagnosticEngine diagnostics,
    ISettingsStore settingsStore,
    ILogger<DriverUpdateCoordinator> logger)
{
    public GateResult CheckPrerequisites(DeviceProfile profile) =>
        PreUpdateGate.Evaluate(profile, power.GetPowerState(), GatedOperation.DriverInstall, settingsStore.Current.MinimumBatteryPercent);

    public async Task<DriverInstallResult> InstallAsync(
        IReadOnlyList<DriverItem> selection,
        DeviceProfile profile,
        bool createRestorePoint,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        var settings = settingsStore.Current;
        var gate = CheckPrerequisites(profile);
        if (!gate.Allowed)
        {
            var diagnosis = diagnostics.Diagnose(new FailureContext
            {
                Kind = FailureItemKind.Driver,
                ItemName = "Driver updates",
                Stage = FailureStage.Prerequisite,
                Output = string.Join(' ', gate.BlockingReasons),
            }) with
            {
                Category = FailureCategory.PowerRequirementNotMet,
                Title = "Connect to AC power first",
                Explanation = string.Join(' ', gate.BlockingReasons),
            };
            logger.LogWarning("Driver install blocked by pre-update gate: {Reasons}", string.Join("; ", gate.BlockingReasons));
            return new DriverInstallResult(false, false, selection.Select(d => new UpdateResult(d.Key, d.DeviceName, UpdateOutcome.Skipped) { Diagnosis = diagnosis, Message = diagnosis.Title }).ToList());
        }

        if (createRestorePoint)
        {
            foreach (var d in selection)
            {
                progress?.Report(new UpdateProgress(d.Key, d.DeviceName, UpdateStage.CheckingPrerequisites, null, "Creating restore point"));
            }

            var (ok, message) = await restorePoints.CreateAsync("AutoUpdater driver update", settings.DryRun, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Restore point: {Ok} {Message}", ok, message);
        }

        return await drivers.InstallAsync(selection, settings.DryRun, progress, cancellationToken).ConfigureAwait(false);
    }
}
