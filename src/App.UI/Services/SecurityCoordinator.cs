using AutoUpdater.Core.Models;
using AutoUpdater.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.UI.Services;

/// <summary>Runs the security check in the background using the latest scan data, and publishes the report to <see cref="AppState"/>.</summary>
public sealed class SecurityCoordinator(AppState state, ISecurityScanner scanner, ISettingsStore settings, ILogger<SecurityCoordinator> logger) : IDisposable
{
    private CancellationTokenSource? cts;

    public Task RunIfEnabledAsync() => settings.Current.EnableSecurityScan ? RunAsync() : Task.CompletedTask;

    public async Task RunAsync()
    {
        if (state.IsSecurityScanning)
        {
            return;
        }

        cts?.Dispose();
        cts = new CancellationTokenSource();
        state.IsSecurityScanning = true;
        state.SecurityStatusText = "Starting security check…";
        try
        {
            var input = new SecurityScanInput(
                state.Software?.Items ?? [],
                state.Drivers?.Drivers ?? [],
                state.Inventory,
                state.WindowsUpdate);
            var progress = new Progress<string>(text => state.SecurityStatusText = text);
            var token = cts.Token;
            state.Security = await Task.Run(() => scanner.ScanAsync(input, progress, token), token).ConfigureAwait(true);
            state.SecurityStatusText = string.Empty;
        }
        catch (OperationCanceledException)
        {
            state.SecurityStatusText = "Security check cancelled.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Security check failed");
            state.SecurityStatusText = "The security check could not complete. See Activity & Logs.";
        }
        finally
        {
            state.IsSecurityScanning = false;
        }
    }

    public void Cancel() => cts?.Cancel();

    public void Dispose() => cts?.Dispose();
}
