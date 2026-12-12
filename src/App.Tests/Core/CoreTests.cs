using System.Runtime.InteropServices;
using AutoUpdater.Core.Abstractions;
using AutoUpdater.Core.Updates;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Core.Elevation;
using AutoUpdater.Core.Execution;
using AutoUpdater.Core.Logging;
using AutoUpdater.Core.Models;
using AutoUpdater.Core.Orchestration;
using AutoUpdater.Core.Settings;
using AutoUpdater.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoUpdater.Tests.Core;

internal sealed class FakeSettings : ISettingsStore
{
    public AppSettings Current { get; } = new();

    public event EventHandler? Changed;

    public void Save() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>Scriptable provider: returns queued results for each UpdateAsync call.</summary>
internal sealed class FakeProvider(params ProviderOperationResult[] results) : ISoftwareProvider
{
    private readonly Queue<ProviderOperationResult> results = new(results);

    public int Calls { get; private set; }

    public List<SoftwareItem> Items { get; } = [];

    public string Name => "Fake";

    public SoftwareSource Source => SoftwareSource.WinGet;

    public int MergePriority => 0;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<IReadOnlyList<SoftwareItem>> DiscoverAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SoftwareItem>>(Items);

    public bool CanUpdate(SoftwareItem item) => true;

    public Task<ProviderOperationResult> UpdateAsync(SoftwareItem item, UpdateRequestOptions options, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(results.Count > 0 ? results.Dequeue() : ProviderOperationResult.Ok());
    }
}

public class OrchestratorTests
{
    private static SoftwareItem Item(string id = "Contoso.Example") => new()
    {
        Id = id, Name = "Example App", Source = SoftwareSource.WinGet, SourceDetail = "winget", ProviderName = "Fake",
        CurrentVersion = "1.0", AvailableVersion = "1.1", Eligibility = UpdateEligibility.UpdateAvailable, UpdateMethod = UpdateMethod.WinGet,
    };

    private static SoftwareUpdateOrchestrator Create(FakeProvider provider, FakeSettings settings) =>
        new([provider], new FailureDiagnosticEngine(), settings, NullLogger<SoftwareUpdateOrchestrator>.Instance,
            max => new RetryPolicy(max, TimeSpan.Zero, (_, _) => Task.CompletedTask));

    [Fact]
    public async Task Dry_run_never_calls_provider()
    {
        var provider = new FakeProvider();
        var settings = new FakeSettings();
        settings.Current.DryRun = true;

        var result = Assert.Single(await Create(provider, settings).UpdateAsync([Item()], null, CancellationToken.None));

        Assert.Equal(UpdateOutcome.DryRun, result.Outcome);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task Excluded_and_pinned_items_are_skipped()
    {
        var provider = new FakeProvider();
        var settings = new FakeSettings();
        settings.Current.ExcludedIds.Add("Contoso.Excluded");
        settings.Current.PinnedVersions["Contoso.Pinned"] = "1.0";

        var results = await Create(provider, settings).UpdateAsync([Item("Contoso.Excluded"), Item("Contoso.Pinned")], null, CancellationToken.None);

        Assert.All(results, r => Assert.Equal(UpdateOutcome.Skipped, r.Outcome));
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task Transient_failures_are_retried_then_succeed()
    {
        var timeout = ProviderOperationResult.Fail(unchecked((int)0x80072EE2), "timeout", FailureStage.Download);
        var provider = new FakeProvider(timeout, timeout, ProviderOperationResult.Ok());

        var result = Assert.Single(await Create(provider, new FakeSettings()).UpdateAsync([Item()], null, CancellationToken.None));

        Assert.Equal(UpdateOutcome.Succeeded, result.Outcome);
        Assert.Equal(3, result.Attempts);
    }

    [Fact]
    public async Task Permanent_failure_is_not_retried_and_is_diagnosed()
    {
        var provider = new FakeProvider(ProviderOperationResult.Fail(unchecked((int)0x8A150011), "hash mismatch", FailureStage.Verify));
        var progress = new List<UpdateProgress>();

        var result = Assert.Single(await Create(provider, new FakeSettings()).UpdateAsync([Item()], new SyncProgress(progress.Add), CancellationToken.None));

        Assert.Equal(UpdateOutcome.Failed, result.Outcome);
        Assert.Equal(1, provider.Calls);
        Assert.Equal(FailureCategory.HashMismatch, result.Diagnosis!.Category);
        Assert.Contains(progress, p => p.Stage == UpdateStage.Failed);
    }

    [Fact]
    public async Task Cancellation_marks_remaining_items_cancelled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var results = await Create(new FakeProvider(), new FakeSettings()).UpdateAsync([Item("A.One"), Item("B.Two")], null, cts.Token);

        Assert.All(results, r => Assert.Equal(UpdateOutcome.Cancelled, r.Outcome));
    }

    [Fact]
    public async Task Reboot_required_success_is_reported()
    {
        var provider = new FakeProvider(ProviderOperationResult.Ok(reboot: true));
        var result = Assert.Single(await Create(provider, new FakeSettings()).UpdateAsync([Item()], null, CancellationToken.None));
        Assert.Equal(UpdateOutcome.SucceededRebootRequired, result.Outcome);
    }

    private sealed class SyncProgress(Action<UpdateProgress> report) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) => report(value);
    }
}

public class MergerTests
{
    [Fact]
    public void Same_app_from_registry_and_winget_becomes_one_row_with_winget_winning()
    {
        var registry = new SoftwareItem { Id = "{GUID-1}", Name = "Example Editor 1.2.3 (x64)", Publisher = "Contoso", Source = SoftwareSource.Registry, ProviderName = "Registry", UpdateMethod = UpdateMethod.Manual, Homepage = "https://example.com", IconPath = @"C:\Apps\editor.exe,0" };
        var winget = new SoftwareItem { Id = "Contoso.ExampleEditor", Name = "Example Editor", Source = SoftwareSource.WinGet, ProviderName = "WinGet", UpdateMethod = UpdateMethod.WinGet, Eligibility = UpdateEligibility.UpdateAvailable, AvailableVersion = "1.3" };

        var merged = SoftwareCatalogMerger.Merge([(registry, 9), (winget, 0)], new AppSettings());

        var item = Assert.Single(merged);
        Assert.Equal("WinGet", item.ProviderName);
        Assert.Contains(SoftwareSource.Registry, item.AlsoSeenIn);
        Assert.Equal("Contoso", item.Publisher);
        Assert.Equal("https://example.com", item.Homepage);
        Assert.Equal(@"C:\Apps\editor.exe,0", item.IconPath);
    }

    [Fact]
    public void Exclusions_and_pins_are_applied()
    {
        var settings = new AppSettings { ExcludedIds = ["Contoso.A"] };
        settings.PinnedVersions["Contoso.B"] = "1.0";
        SoftwareItem Make(string id, string name) => new() { Id = id, Name = name, Source = SoftwareSource.WinGet, ProviderName = "WinGet", Eligibility = UpdateEligibility.UpdateAvailable, UpdateMethod = UpdateMethod.WinGet };

        var merged = SoftwareCatalogMerger.Merge([(Make("Contoso.A", "Alpha"), 0), (Make("Contoso.B", "Beta"), 0)], settings);

        Assert.Equal(UpdateEligibility.Excluded, merged.Single(i => i.Id == "Contoso.A").Eligibility);
        Assert.Equal(UpdateEligibility.Pinned, merged.Single(i => i.Id == "Contoso.B").Eligibility);
    }

    [Theory]
    [InlineData("Mozilla Example (x64 en-US)", "mozillaexample")]
    [InlineData("Example Tool 3.2.1", "exampletool")]
    [InlineData("Example Tool 64-bit", "exampletool")]
    public void Normalizes_names(string input, string expected) => Assert.Equal(expected, SoftwareCatalogMerger.NormalizeName(input));
}

public class RulesTests
{
    [Fact]
    public void Laptop_on_battery_blocks_driver_install()
    {
        var gate = PreUpdateGate.Evaluate(DeviceProfile.Laptop, new PowerState(true, false, 80, false), GatedOperation.DriverInstall, 50);
        Assert.False(gate.Allowed);
    }

    [Fact]
    public void Laptop_low_battery_blocks_even_on_ac()
    {
        var gate = PreUpdateGate.Evaluate(DeviceProfile.Handheld, new PowerState(true, true, 20, true), GatedOperation.DriverInstall, 50);
        Assert.False(gate.Allowed);
        Assert.Single(gate.BlockingReasons);
    }

    [Fact]
    public void Desktop_is_allowed_and_app_updates_are_never_power_gated()
    {
        Assert.True(PreUpdateGate.Evaluate(DeviceProfile.Desktop, new PowerState(false, true, null, false), GatedOperation.DriverInstall, 50).Allowed);
        Assert.True(PreUpdateGate.Evaluate(DeviceProfile.Laptop, new PowerState(true, false, 10, false), GatedOperation.AppUpdate, 50).Allowed);
    }

    [Fact]
    public void Vm_guest_drivers_come_first()
    {
        Assert.Equal(0, DriverPrioritizer.PriorityFor(DeviceProfile.VirtualMachine, "Display", "Microsoft Hyper-V Video"));
        Assert.True(DriverPrioritizer.PriorityFor(DeviceProfile.Handheld, "Display") < DriverPrioritizer.PriorityFor(DeviceProfile.Handheld, "USB"));
    }

    [Fact]
    public void Health_score_penalizes_problems()
    {
        var (score, notes) = HealthScore.Calculate(null, outdatedApps: 5, pendingDrivers: 1, problemDevices: 1);
        Assert.Equal(100 - 5 - 3 - 10, score);
        Assert.Equal(3, notes.Count);
    }

    [Theory]
    [InlineData("1.2.10", "1.2.9", 1)]
    [InlineData("F15", "F16", -1)]
    [InlineData("3024", "2613", 1)]
    [InlineData("1.0", "1.0.0", 0)]
    public void Version_comparison(string a, string b, int sign) => Assert.Equal(sign, Math.Sign(VersionComparer.Compare(a, b)));

    [Fact]
    public async Task Retry_policy_stops_when_not_retryable()
    {
        var calls = 0;
        var policy = new RetryPolicy(5, TimeSpan.Zero, (_, _) => Task.CompletedTask);
        var (_, attempts) = await policy.ExecuteAsync((_, _) => Task.FromResult(++calls), r => r < 2, null, CancellationToken.None);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void Retry_delay_is_exponential()
    {
        var policy = new RetryPolicy(4, TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(2), policy.GetDelay(2));
        Assert.Equal(TimeSpan.FromSeconds(4), policy.GetDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(8), policy.GetDelay(4));
    }
}

public class SecurityTests
{
    [Fact]
    public void Redactor_removes_personal_and_secret_data()
    {
        var r = new LogRedactor(@"C:\Users\sampleuser", "sampleuser", "SAMPLE-PC");
        var text = r.Redact(@"Path C:\Users\sampleuser\AppData and C:\Users\otheruser\x on SAMPLE-PC by sampleuser mail a.b@example.com token=abc123 Authorization: Bearer xyz.abc");

        Assert.DoesNotContain("sampleuser", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("otheruser", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SAMPLE-PC", text, StringComparison.Ordinal);
        Assert.DoesNotContain("a.b@example.com", text, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", text, StringComparison.Ordinal);
        Assert.Contains("%USERPROFILE%", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Elevated_worker_rejects_requests_outside_handoff_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "autoupdater-tests-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(root);
        Directory.CreateDirectory(root);
        var outside = Path.Combine(root, "evil.request.json");
        await File.WriteAllTextAsync(outside, "{}");

        var code = await ElevatedTaskHost.RunFromFileAsync(outside, paths, [], CancellationToken.None);

        Assert.Equal(2, code);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task Unknown_operation_has_no_handler()
    {
        var result = await ElevatedTaskHost.DispatchAsync(new ElevatedTaskRequest { Operation = ElevatedOperation.ChocolateyUpgrade }, [], CancellationToken.None);
        Assert.False(result.Success);
    }

    [Fact]
    public void Environment_overrides_apply()
    {
        var s = new AppSettings();
        EnvironmentOverrides.Apply(s, new Dictionary<string, string?>
        {
            [EnvironmentOverrides.DryRun] = "true",
            [EnvironmentOverrides.Profile] = "handheld",
            [EnvironmentOverrides.DisableScoop] = "1",
        });

        Assert.True(s.DryRun);
        Assert.Equal(DeviceProfile.Handheld, s.ProfileOverride);
        Assert.False(s.EnableScoop);
    }
}

public class ScanAndUpdateTests
{
    [Fact]
    public async Task Incremental_discovery_is_published_before_the_provider_finishes()
    {
        var provider = new PartialProvider();
        var orchestrator = new SoftwareUpdateOrchestrator([provider], new FailureDiagnosticEngine(), new FakeSettings(), NullLogger<SoftwareUpdateOrchestrator>.Instance);
        var counts = new List<int>();
        var progress = new SyncProgress<SoftwareScanResult>(r => counts.Add(r.Items.Count));

        var result = await orchestrator.ScanAsync(CancellationToken.None, progress);

        Assert.Contains(1, counts);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2, counts[^1]);
    }

    [Fact]
    public void Scan_cache_round_trips_apps_and_drivers()
    {
        var dir = Path.Combine(Path.GetTempPath(), "autoupdater-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "scan-cache.json");
        var app = new SoftwareItem
        {
            Id = "Contoso.Example",
            Name = "Example",
            Source = SoftwareSource.WinGet,
            ProviderName = "WinGet",
            IconPath = @"C:\Apps\example.exe",
            Eligibility = UpdateEligibility.UpdateAvailable,
            UpdateMethod = UpdateMethod.WinGet,
            AvailableVersion = "2.0",
        };
        var driver = new DriverItem { DeviceName = "Example Display", Status = DriverStatus.UpdateAvailable, Presence = DevicePresence.Present, UpdateId = "guid" };
        var software = new SoftwareScanResult([app], [], DateTimeOffset.Parse("2026-12-12T00:00:00Z"));
        var drivers = new DriverScanResult([driver], software.CompletedAt, null);

        ScanCache.Save(path, software.CompletedAt, software, drivers, new WindowsUpdateStatus { PendingUpdates = ["Example quality update"] });
        var loaded = ScanCache.TryLoad(path);

        Assert.NotNull(loaded);
        Assert.Equal("Example", loaded.Software.Items[0].Name);
        Assert.Equal(@"C:\Apps\example.exe", loaded.Software.Items[0].IconPath);
        Assert.Equal("Example Display", loaded.Drivers.Drivers[0].DeviceName);
        Assert.Equal("Example quality update", Assert.Single(loaded.WindowsUpdate!.PendingUpdates));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void Update_rules_accept_a_newer_signed_release_and_reject_other_urls()
    {
        Assert.True(AppUpdateRules.IsSafeRepository("contoso/AutoUpdater"));
        Assert.False(AppUpdateRules.IsSafeRepository("https://github.com/contoso/AutoUpdater"));
        Assert.False(AppUpdateRules.IsSafeRepository("../contoso"));

        var current = new Version(0, 1, 0);
        Assert.True(AppUpdateRules.IsNewer(current, new Version(0, 2, 0)));
        Assert.False(AppUpdateRules.IsNewer(current, current));
        Assert.Equal(new Version(1, 2, 0), AppUpdateRules.ParseVersion("v1.2.0+abc"));
        Assert.Null(AppUpdateRules.ParseVersion("v1.2.0-beta"));

        const string sums = """
            aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  AutoUpdater-Setup-0.2.0-x64.exe
            bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb *SHA256SUMS.txt
            """;
        Assert.Equal(new string('a', 64), AppUpdateRules.ReadChecksum(sums, "AutoUpdater-Setup-0.2.0-x64.exe"));
        Assert.False(AppUpdateRules.HashesEqual(new string('b', 64), [0xAA]));

        var json = """
            {
              "tag_name": "v0.2.0",
              "assets": [
                {"name": "AutoUpdater-Setup-0.2.0-x64.exe", "browser_download_url": "https://github.com/contoso/AutoUpdater/releases/download/v0.2.0/AutoUpdater-Setup-0.2.0-x64.exe"},
                {"name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/contoso/AutoUpdater/releases/download/v0.2.0/SHA256SUMS.txt"},
                {"name": "notes.txt", "browser_download_url": "https://evil.example/notes.txt"}
              ]
            }
            """;
        var pick = AppUpdateRules.ParseRelease(json, "contoso/AutoUpdater", current, Architecture.X64);
        Assert.NotNull(pick.Offer);
        Assert.Equal("AutoUpdater-Setup-0.2.0-x64.exe", pick.Offer.InstallerFileName);
        Assert.False(AppUpdateRules.IsReleaseAssetUrl("https://evil.example/AutoUpdater-Setup-0.2.0-x64.exe", "contoso/AutoUpdater"));
    }

    private sealed class PartialProvider : ISoftwareProvider, IIncrementalDiscoverer
    {
        public string Name => "Partial";

        public SoftwareSource Source => SoftwareSource.WinGet;

        public int MergePriority => 0;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<IReadOnlyList<SoftwareItem>> DiscoverAsync(CancellationToken cancellationToken) =>
            DiscoverIncrementalAsync(new SyncProgress<IReadOnlyList<SoftwareItem>>(_ => { }), cancellationToken);

        public async Task<IReadOnlyList<SoftwareItem>> DiscoverIncrementalAsync(IProgress<IReadOnlyList<SoftwareItem>> partial, CancellationToken cancellationToken)
        {
            partial.Report([Item("Early")]);
            await Task.Yield();
            return [Item("Early"), Item("Late")];
        }

        public bool CanUpdate(SoftwareItem item) => false;

        public Task<ProviderOperationResult> UpdateAsync(SoftwareItem item, UpdateRequestOptions options, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(ProviderOperationResult.Fail(null, "no", FailureStage.Check));

        private static SoftwareItem Item(string name) => new()
        {
            Id = name,
            Name = name,
            Source = SoftwareSource.WinGet,
            ProviderName = "Partial",
            UpdateMethod = UpdateMethod.WinGet,
        };
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
