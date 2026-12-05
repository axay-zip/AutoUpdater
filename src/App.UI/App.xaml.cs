using AutoUpdater.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AutoUpdater.UI;

/// <summary>Application object: builds the DI container and opens the main window.</summary>
public partial class App : Application
{
    private Window? window;

    public App()
    {
        InitializeComponent();
        Services = ServiceRegistration.Build(isElevatedWorker: false);
        UnhandledException += (_, e) =>
        {
            Services.GetRequiredService<ILogger<App>>().LogError(e.Exception, "Unhandled UI exception");
            e.Handled = true;
        };
    }

    public static ServiceProvider Services { get; private set; } = null!;

    public static DispatcherQueue? UiDispatcher { get; private set; }

    public static Window? MainWindowInstance { get; private set; }

    public static T GetService<T>()
        where T : notnull => Services.GetRequiredService<T>();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        UiDispatcher = DispatcherQueue.GetForCurrentThread();
        window = new MainWindow();
        MainWindowInstance = window;
        window.Activate();
    }
}
