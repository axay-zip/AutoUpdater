using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Elevation;
using AutoUpdater.Core.Execution;
using AutoUpdater.Core.Logging;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Orchestration;
using AutoUpdater.Core.Settings;
using AutoUpdater.Diagnostics;
using AutoUpdater.Hardware.Bios;
using AutoUpdater.Hardware.Drivers;
using AutoUpdater.Hardware.Inventory;
using AutoUpdater.Hardware.Profile;
using AutoUpdater.Providers.PackageManagers;
using AutoUpdater.Providers.Windows;
using AutoUpdater.Providers.WinGet;
using AutoUpdater.Core.Updates;
using AutoUpdater.Security;
using AutoUpdater.Security.Feeds;
using AutoUpdater.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.UI.Services;

/// <summary>Composition root: wires Core, Diagnostics, Providers and Hardware into the UI (or the elevated worker).</summary>
public static class ServiceRegistration
{
    public static ServiceProvider Build(bool isElevatedWorker)
    {
        var services = new ServiceCollection();
        var paths = new AppPaths();
        var settings = new JsonSettingsStore(paths);
        var sink = new InMemoryLogSink();
        var level = Enum.TryParse<LogLevel>(settings.Current.LogLevel, true, out var l) ? l : LogLevel.Information;

        services.AddSingleton(paths);
        services.AddSingleton<ISettingsStore>(settings);
        services.AddSingleton(sink);
        services.AddLogging(b => b
            .ClearProviders()
            .SetMinimumLevel(level)
            .AddProvider(new RotatingFileLoggerProvider(
                isElevatedWorker ? paths.MachineLogDirectory : paths.UserLogDirectory,
                isElevatedWorker ? "autoupdater-elevated" : "autoupdater",
                level,
                LogRedactor.ForCurrentUser(),
                isElevatedWorker ? null : sink)));

        // Core services
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IFailureDiagnosticEngine, FailureDiagnosticEngine>();
        services.AddSingleton<IElevationService, ElevationService>();

        // Elevated task handlers (allow-list)
        services.AddSingleton<IElevatedTaskHandler, CreateRestorePointHandler>();
        services.AddSingleton<IElevatedTaskHandler, InstallDriverUpdatesHandler>();
        services.AddSingleton<IElevatedTaskHandler, ChocolateyUpgradeHandler>();

        if (isElevatedWorker)
        {
            return services.BuildServiceProvider();
        }

        // Software providers (order does not matter; MergePriority decides)
        services.AddSingleton<ISoftwareProvider, WinGetProvider>();
        services.AddSingleton<ISoftwareProvider, AppxStoreProvider>();
        services.AddSingleton<ISoftwareProvider, RegistryProvider>();
        services.AddSingleton<ISoftwareProvider, ChocolateyProvider>();
        services.AddSingleton<ISoftwareProvider, ScoopProvider>();
        services.AddSingleton<ISoftwareProvider, PortableAppsProvider>();
        services.AddSingleton<SoftwareUpdateOrchestrator>();

        // Hardware, drivers, BIOS
        services.AddSingleton<IDeviceProfileDetector, DeviceProfileDetector>();
        services.AddSingleton<IHardwareInventoryService, HardwareInventoryService>();
        services.AddSingleton<IPowerStatusService, PowerStatusService>();
        services.AddSingleton<IRebootStatusService, RebootStatusService>();
        services.AddSingleton<IWindowsUpdateStatusService, WindowsUpdateStatusService>();
        services.AddSingleton<IRestorePointService, RestorePointService>();
        services.AddSingleton<IDriverProvider, WindowsDriverProvider>();
        services.AddSingleton<IBiosAdvisor, BiosAdvisor>();
        services.AddSingleton<DriverUpdateCoordinator>();

        // Security check (vulnerabilities + PQC readiness)
        services.AddSingleton<FeedCache>();
        services.AddSingleton<NvdClient>();
        services.AddSingleton<ISecurityScanner, SecurityScanner>();
        services.AddSingleton<SecurityCoordinator>();

        services.AddSingleton(_ =>
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            return new GitHubAppUpdateClient(http);
        });
        services.AddSingleton<AppUpdateCoordinator>();

        // UI state and view models (singletons so state survives page navigation)
        services.AddSingleton<AppState>();
        services.AddSingleton<ScanCoordinator>();
        services.AddSingleton<UpdateCoordinator>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<AppsViewModel>();
        services.AddSingleton<DriversViewModel>();
        services.AddSingleton<SystemInfoViewModel>();
        services.AddSingleton<BiosAdvisorViewModel>();
        services.AddSingleton<ActivityViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<SecurityViewModel>();

        return services.BuildServiceProvider();
    }
}
