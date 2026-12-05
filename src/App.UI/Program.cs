using System.Runtime.InteropServices;
using AutoUpdater.Core.Elevation;
using AutoUpdater.Core.Settings;
using AutoUpdater.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AutoUpdater.UI;

/// <summary>
/// Custom entry point (DISABLE_XAML_GENERATED_MAIN). The same signed executable serves two roles:
///   AutoUpdater.exe                             -> WinUI 3 app, runs as the standard user.
///   AutoUpdater.exe --elevated-task &lt;file&gt;     -> headless elevated worker (started via UAC "runas"),
///                                                  executes one allow-listed privileged task and exits.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == ElevationService.WorkerSwitch)
        {
            return RunElevatedWorker(args[1]);
        }

        XamlCheckProcessRequirements();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callbackParams =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    private static int RunElevatedWorker(string requestPath)
    {
        using var services = ServiceRegistration.Build(isElevatedWorker: true);
        var paths = services.GetRequiredService<AppPaths>();
        var handlers = services.GetServices<IElevatedTaskHandler>();
        return ElevatedTaskHost.RunFromFileAsync(requestPath, paths, handlers, CancellationToken.None).GetAwaiter().GetResult();
    }

    // Exported by Microsoft.ui.xaml.dll; verifies the process can host WinUI (same call the generated Main makes).
    [DllImport("Microsoft.ui.xaml.dll")]
    private static extern void XamlCheckProcessRequirements();
}
