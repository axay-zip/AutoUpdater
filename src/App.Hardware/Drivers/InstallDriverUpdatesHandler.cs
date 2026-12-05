using System.Runtime.InteropServices;
using AutoUpdater.Core.Elevation;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Hardware.Drivers;

/// <summary>
/// Elevated worker side of driver installation through Windows Update Agent.
/// Accepts only GUID update ids that are currently offered as driver updates; updates that require accepting
/// license terms are NOT auto-accepted — they are reported back so the user can install them from Settings.
/// </summary>
public sealed class InstallDriverUpdatesHandler(ILogger<InstallDriverUpdatesHandler> logger) : IElevatedTaskHandler
{
    /// <summary>Per-item code meaning "license terms must be accepted by the user".</summary>
    public const int EulaRequiredCode = -2;

    // IUpdateInstallationResult.ResultCode: 2 = Succeeded, 3 = SucceededWithErrors (OperationResultCode).
    private const int OrcSucceeded = 2;
    private const int OrcSucceededWithErrors = 3;

    public ElevatedOperation Operation => ElevatedOperation.InstallDriverUpdates;

    public Task<ElevatedTaskResult> ExecuteAsync(ElevatedTaskRequest request, CancellationToken cancellationToken)
    {
        if (request.Arguments.Count == 0 || request.Arguments.Any(a => !Guid.TryParse(a, out _)))
        {
            throw new ArgumentException("Driver update ids must be GUIDs.");
        }

        var wanted = new HashSet<string>(request.Arguments, StringComparer.OrdinalIgnoreCase);
        if (request.DryRun)
        {
            return Task.FromResult(new ElevatedTaskResult { Success = true, Output = $"[dry-run] Would install {wanted.Count} driver update(s)." });
        }

        // WUA calls are synchronous; run on a dedicated thread.
        return Task.Run(() => Install(wanted), cancellationToken);
    }

    private ElevatedTaskResult Install(HashSet<string> wanted)
    {
        var result = new ElevatedTaskResult();
        try
        {
            var session = WindowsUpdateAgent.CreateSession();
            WindowsUpdateAgent.SearchDrivers(out var raw);
            var collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl") ?? throw new COMException("UpdateColl unavailable");
            dynamic collection = Activator.CreateInstance(collType)!;
            var order = new List<string>();

            int count = raw.Count;
            for (var i = 0; i < count; i++)
            {
                dynamic u = raw[i];
                string id = u.Identity.UpdateID;
                if (!wanted.Contains(id))
                {
                    continue;
                }

                if (!(bool)u.EulaAccepted)
                {
                    result.ItemCodes[id] = EulaRequiredCode;
                    continue;
                }

                collection.Add(u);
                order.Add(id);
            }

            foreach (var missing in wanted.Where(w => !order.Contains(w, StringComparer.OrdinalIgnoreCase) && !result.ItemCodes.ContainsKey(w)))
            {
                result.ItemCodes[missing] = unchecked((int)0x80240017); // WU_E_NOT_APPLICABLE: no longer offered.
            }

            if (order.Count > 0)
            {
                dynamic downloader = session.CreateUpdateDownloader();
                downloader.Updates = collection;
                downloader.Download();

                dynamic installer = session.CreateUpdateInstaller();
                installer.Updates = collection;
                dynamic install = installer.Install();
                result.RebootRequired = (bool)install.RebootRequired;

                for (var i = 0; i < order.Count; i++)
                {
                    dynamic r = install.GetUpdateResult(i);
                    int code = r.ResultCode;
                    int hr = r.HResult;
                    result.ItemCodes[order[i]] = code is OrcSucceeded or OrcSucceededWithErrors ? 0 : (hr != 0 ? hr : -1);
                }
            }

            result.Success = result.ItemCodes.Values.All(c => c == 0) && order.Count > 0;
            result.ExitCode = result.Success ? 0 : 1;
            result.Output = $"Installed {result.ItemCodes.Values.Count(c => c == 0)} of {wanted.Count} driver update(s).";
        }
        catch (COMException ex)
        {
            logger.LogError(ex, "Windows Update driver install failed");
            result.Success = false;
            result.ExitCode = ex.HResult;
            result.Error = ex.Message;
        }

        logger.LogInformation("Driver install: {Output} reboot={Reboot}", result.Output ?? result.Error, result.RebootRequired);
        return result;
    }
}
