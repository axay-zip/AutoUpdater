using System.ComponentModel;
using AutoUpdater.Core.Diagnostics;
using AutoUpdater.Diagnostics;

namespace AutoUpdater.Tests.Diagnostics;

public class FailureDiagnosticEngineTests
{
    private readonly FailureDiagnosticEngine engine = new();

    private static FailureContext Ctx(int? exit = null, string? output = null, string source = "winget", Exception? ex = null, FailureStage stage = FailureStage.Install) => new()
    {
        ItemName = "Example Editor",
        ItemId = "Contoso.ExampleEditor",
        Publisher = "Contoso Ltd.",
        Homepage = "https://example.com/download",
        Source = source,
        ExitCode = exit,
        Output = output,
        Exception = ex,
        Stage = stage,
    };

    [Theory]
    [InlineData(unchecked((int)0x8A150011), FailureCategory.HashMismatch)]
    [InlineData(unchecked((int)0x8A150101), FailureCategory.AppRunningFileLocked)]
    [InlineData(unchecked((int)0x80070020), FailureCategory.AppRunningFileLocked)]
    [InlineData(unchecked((int)0x80072EE2), FailureCategory.NetworkTimeout)]
    [InlineData(unchecked((int)0x80072F8F), FailureCategory.ProxyOrTlsBlocked)]
    [InlineData(1618, FailureCategory.AnotherInstallInProgress)]
    [InlineData(1223, FailureCategory.UacDeclined)]
    [InlineData(unchecked((int)0x80070005), FailureCategory.PermissionDenied)]
    public void Known_exit_codes_map_to_categories(int code, FailureCategory expected) =>
        Assert.Equal(expected, engine.Diagnose(Ctx(code)).Category);

    [Theory]
    [InlineData("Installer hash does not match; this cannot be overridden when running as admin", FailureCategory.HashMismatch)]
    [InlineData("Application is currently running. Exit the application then try again.", FailureCategory.AppRunningFileLocked)]
    [InlineData("The operation timed out", FailureCategory.NetworkTimeout)]
    [InlineData("This app is disabled by your administrator", FailureCategory.PolicyBlocked)]
    [InlineData("no silent package available", FailureCategory.NoSilentPackage)]
    public void Output_text_maps_to_categories(string output, FailureCategory expected) =>
        Assert.Equal(expected, engine.Diagnose(Ctx(1, output)).Category);

    [Fact]
    public void Exceptions_take_precedence()
    {
        Assert.Equal(FailureCategory.Cancelled, engine.Diagnose(Ctx(ex: new OperationCanceledException())).Category);
        Assert.Equal(FailureCategory.UacDeclined, engine.Diagnose(Ctx(ex: new Win32Exception(1223))).Category);
        Assert.Equal(FailureCategory.NetworkUnavailable, engine.Diagnose(Ctx(ex: new HttpRequestException("offline"))).Category);
    }

    [Fact]
    public void Diagnosis_is_never_a_raw_code_only()
    {
        var d = engine.Diagnose(Ctx(unchecked((int)0x80070020)));

        Assert.False(string.IsNullOrWhiteSpace(d.Title));
        Assert.False(string.IsNullOrWhiteSpace(d.Explanation));
        Assert.NotEmpty(d.Steps);
        Assert.Equal("0x80070020 (ERROR_SHARING_VIOLATION)", d.CodeDisplay);
        Assert.True(d.SuggestCloseApp);
    }

    [Fact]
    public void Steps_are_tailored_to_item_and_source()
    {
        var d = engine.Diagnose(Ctx(unchecked((int)0x8A150101)));

        Assert.Contains(d.Steps, s => s.Contains("Example Editor", StringComparison.Ordinal));
        Assert.Contains(d.Steps, s => s.Contains("winget upgrade --id Contoso.ExampleEditor", StringComparison.Ordinal));
    }

    [Fact]
    public void Manual_steps_use_official_homepage_and_signature_check()
    {
        var d = engine.Diagnose(Ctx(null, "no silent package available", source: "Registry", stage: FailureStage.Check));

        Assert.Contains(d.Steps, s => s.Contains("https://example.com/download", StringComparison.Ordinal));
        Assert.Contains(d.Steps, s => s.Contains("Digital Signatures", StringComparison.Ordinal) && s.Contains("Contoso Ltd.", StringComparison.Ordinal));
        Assert.Contains(d.Links, l => l.Uri == "https://example.com/download");
    }

    [Fact]
    public void Store_items_get_store_links()
    {
        var d = engine.Diagnose(Ctx(null, "no silent package available", source: "msstore") with { ItemId = "9ABCDEFGHJKL", Homepage = null });

        Assert.Contains(d.Links, l => l.Uri == "ms-windows-store://pdp/?ProductId=9ABCDEFGHJKL");
    }

    [Fact]
    public void Network_failures_are_transient_hash_mismatch_is_not()
    {
        Assert.True(engine.Diagnose(Ctx(unchecked((int)0x80072EE2))).IsTransient);
        Assert.False(engine.Diagnose(Ctx(unchecked((int)0x8A150011))).IsTransient);
    }

    [Fact]
    public void Offer_for_absent_hardware_is_explained()
    {
        var d = engine.Diagnose(new FailureContext { Kind = FailureItemKind.Driver, ItemName = "Example GPU", Source = "Windows Update", Stage = FailureStage.Check, Output = "no matching device" });

        Assert.Equal(FailureCategory.DeviceNotPresent, d.Category);
        Assert.Contains("not found", d.Title, StringComparison.Ordinal);
        Assert.Contains(d.Steps, s => s.Contains("Show hidden devices", StringComparison.Ordinal));
    }

    [Fact]
    public void Driver_fallback_gives_device_manager_steps()
    {
        var d = engine.Diagnose(new FailureContext { Kind = FailureItemKind.Driver, ItemName = "Example Display Adapter", DeviceClass = "Display", Source = "Windows Update", ExitCode = 12345 });

        Assert.Contains(d.Steps, s => s.Contains("Device Manager", StringComparison.Ordinal));
        Assert.Contains(d.Links, l => l.Uri == "ms-settings:windowsupdate-optionalupdates");
    }
}
