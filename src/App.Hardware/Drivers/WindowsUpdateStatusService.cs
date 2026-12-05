using System.Runtime.InteropServices;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Models;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Hardware.Drivers;

/// <summary>
/// Reads Windows Update state without changing anything: pending software updates (search only — nothing is
/// downloaded or installed), restart requirement and Windows' own last check / install times.
/// </summary>
public sealed class WindowsUpdateStatusService(IRebootStatusService reboot, ILogger<WindowsUpdateStatusService> logger) : IWindowsUpdateStatusService
{
    public Task<WindowsUpdateStatus> GetStatusAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var (lastSearch, lastInstall) = WindowsUpdateAgent.GetAutomaticUpdatesResults();
        var status = new WindowsUpdateStatus
        {
            RebootPending = reboot.IsRebootPending(),
            LastSearchSuccess = lastSearch,
            LastInstallSuccess = lastInstall,
            CheckedAt = DateTimeOffset.Now,
        };

        try
        {
            var pending = WindowsUpdateAgent.SearchPendingSoftwareUpdates();
            logger.LogInformation("Windows Update: {Count} pending update(s), reboot pending={Reboot}", pending.Count, status.RebootPending);
            return status with { PendingUpdates = pending.Select(p => p.Title).ToList(), PendingDetails = pending };
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            logger.LogWarning(ex, "Windows Update status search failed");
            return status with { Error = "Windows Update could not be queried (service stopped, disabled by policy, or offline)." };
        }
    }, cancellationToken);
}
