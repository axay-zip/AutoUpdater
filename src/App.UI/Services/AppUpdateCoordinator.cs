using System.Diagnostics;
using AutoUpdater.Core;
using AutoUpdater.Core.Settings;
using AutoUpdater.Core.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace AutoUpdater.UI.Services;

/// <summary>
/// Checks GitHub for a newer AutoUpdater release, verifies the installer, and launches it.
/// The running app exits so Inno Setup can replace the files.
/// </summary>
public sealed class AppUpdateCoordinator(AppState state, ISettingsStore settings, AppPaths paths, GitHubAppUpdateClient client, ILogger<AppUpdateCoordinator> logger)
{
    private AppUpdateOffer? offer;

    public async Task<string> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var check = await client.CheckAsync(settings.Current.UpdateRepository, cancellationToken).ConfigureAwait(true);
            offer = check.Offer;
            state.AppUpdateAvailable = check.Available;
            state.AppUpdateTitle = check.Available ? $"Update {check.Offer!.VersionText}" : string.Empty;
            state.AppUpdateMessage = check.Message;
            return check.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return "Update check cancelled.";
            }

            logger.LogInformation(ex, "AutoUpdater update check failed");
            state.AppUpdateAvailable = false;
            offer = null;
            var message = "Could not check for an AutoUpdater update. Try again when GitHub is reachable.";
            state.AppUpdateMessage = message;
            return message;
        }
    }

    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        if (offer is null || state.AppUpdateBusy)
        {
            return;
        }

        state.AppUpdateBusy = true;
        state.AppUpdateMessage = $"Downloading {offer.VersionText}…";
        try
        {
            var path = await client.DownloadVerifiedAsync(offer, paths.UpdateDirectory, cancellationToken).ConfigureAwait(true);
            if (settings.Current.DryRun)
            {
                state.AppUpdateMessage = "Dry-run: the installer was verified and was not launched.";
                return;
            }

            var scope = IsMachineInstall() ? "/ALLUSERS" : "/CURRENTUSER";
            Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                ArgumentList = { scope, "/NORESTART" },
            });
            state.AppUpdateMessage = "Starting the installer…";
            Application.Current.Exit();
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "AutoUpdater installer download failed");
            state.AppUpdateMessage = ex is InvalidDataException ? ex.Message : "The download failed. The installer was not started.";
        }
        finally
        {
            state.AppUpdateBusy = false;
        }
    }

    /// <summary>Program Files means the current copy was installed for all users.</summary>
    private static bool IsMachineInstall()
    {
        var folder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return folder.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase);
    }
}
