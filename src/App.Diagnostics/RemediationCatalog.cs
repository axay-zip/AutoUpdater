using System.Text.RegularExpressions;
using AutoUpdater.Core.Diagnostics;

namespace AutoUpdater.Diagnostics;

/// <summary>
/// Builds the user-facing explanation and numbered manual steps for each failure category,
/// tailored to the item (name, id, publisher, homepage) and its source (winget, Store, Chocolatey, Scoop, Registry, driver).
/// </summary>
internal static partial class RemediationCatalog
{
    private const string AppInstallerStoreId = "9NBLGGH4NNS1"; // "App Installer" (provides winget) in Microsoft Store.

    public static FailureDiagnosis Build(FailureCategory category, FailureContext ctx, string? code)
    {
        var s = new StepContext(ctx);
        var d = category switch
        {
            FailureCategory.AppRunningFileLocked => Make(
                $"{s.Name} is running — its files are locked",
                $"The installer could not replace files of {s.Name} because the application (or one of its background processes) is open. Nothing was changed; the current version still works.",
                [
                    $"Save your work and close {s.Name}, including any tray icon (right-click it → Exit/Quit).",
                    $"Open Task Manager (Ctrl+Shift+Esc) → Details and make sure no {s.Name} process is still running; end it if present.",
                    s.RetryStep,
                    "If it still fails, restart Windows and run the update before opening the application again.",
                ],
                transient: false, closeApp: true),

            FailureCategory.HashMismatch => Make(
                "Downloaded installer does not match the expected checksum",
                $"The file downloaded for {s.Name} has a different SHA-256 hash than the package manifest. Usually the publisher replaced the installer and the manifest has not been updated yet; rarely, the download was tampered with or corrupted. The installer was NOT run.",
                [
                    "Do not bypass the hash check.",
                    s.IsWinget ? "Run: winget source update   (refreshes manifests), then retry later — manifests are usually fixed within a day or two." : "Wait a day and retry; the package maintainer usually fixes the checksum quickly.",
                    s.OfficialSourceStep,
                    s.VerifySignatureStep,
                    "Run the verified installer and follow its prompts to complete the upgrade.",
                ]),

            FailureCategory.NetworkTimeout or FailureCategory.NetworkUnavailable => Make(
                category == FailureCategory.NetworkTimeout ? "The download timed out" : "The download server could not be reached",
                $"The update for {s.Name} could not be downloaded. The connection was {(category == FailureCategory.NetworkTimeout ? "too slow or interrupted" : "unavailable (offline, DNS failure or the server is down)")}. Automatic retries were attempted.",
                [
                    "Check that this device is online (open any website).",
                    "If you are on a VPN, metered or captive-portal network (hotel, airport), connect properly or switch networks.",
                    s.RetryStep,
                    s.OfficialSourceStep,
                ],
                transient: true,
                links: [new("Network status", "ms-settings:network-status")]),

            FailureCategory.ProxyOrTlsBlocked => Make(
                "A proxy, firewall or TLS inspection blocked the download",
                $"The secure connection used to download {s.Name} was rejected. Corporate proxies, antivirus HTTPS scanning, or a wrong system clock commonly cause this.",
                [
                    "Make sure the date, time and time zone of this PC are correct (Settings → Time & language).",
                    "If you use a proxy, confirm it is configured in Settings → Network & internet → Proxy.",
                    "Temporarily disable HTTPS/SSL scanning in third-party antivirus, or ask your IT department to allow the download host.",
                    s.RetryStep,
                    s.OfficialSourceStep,
                ],
                links: [new("Proxy settings", "ms-settings:network-proxy")]),

            FailureCategory.InteractiveInstallerRequired => Make(
                "This installer needs you to click through it",
                $"{s.Name} does not offer a fully silent upgrade. It has to be completed with the installer's own window.",
                [
                    s.IsWinget ? $"Run: winget upgrade --id {s.Id} --exact --interactive" : s.OfficialSourceStep,
                    "Follow the installer's prompts; accept the license and keep your existing settings when asked.",
                    "Come back and click Scan to confirm the new version is detected.",
                ]),

            FailureCategory.PermissionDenied => Make(
                "Administrator permission is required",
                $"Updating {s.Name} needs to write to protected folders or the registry. The update ran without administrator rights and was refused.",
                [
                    "Click Retry and accept the Windows administrator (UAC) prompt when it appears.",
                    s.IsChoco ? $"Or open Terminal as administrator and run: choco upgrade {s.Id} -y" : s.IsWinget ? $"Or open Terminal as administrator and run: winget upgrade --id {s.Id} --exact" : "Or run the vendor's installer with right-click → Run as administrator.",
                    "On a work/school PC without admin rights, ask your IT department to deploy the update.",
                ],
                elevate: true),

            FailureCategory.UacDeclined => Make(
                "Administrator permission was declined",
                "The Windows UAC prompt was cancelled or timed out, so nothing was installed.",
                [
                    "Click Retry and choose Yes on the User Account Control prompt.",
                    "If you don't see the prompt, look for a flashing shield icon in the taskbar.",
                    "If you cannot approve it, ask an administrator of this PC to run the update.",
                ],
                elevate: true),

            FailureCategory.StoreOrAppInstallerMissing => Make(
                "Microsoft Store or App Installer (winget) is missing or disabled",
                "The Windows Package Manager (winget) comes with the 'App Installer' package from Microsoft Store. It is missing, outdated, or the Store is removed/disabled on this PC.",
                [
                    "Open Microsoft Store and install or update 'App Installer'.",
                    "If the Store is blocked by your organisation, ask IT to deploy App Installer, or install updates directly from each publisher's website.",
                    "Restart AutoUpdater and click Scan.",
                ],
                links: [new("App Installer in Microsoft Store", $"ms-windows-store://pdp/?ProductId={AppInstallerStoreId}")]),

            FailureCategory.PolicyBlocked => Make(
                "An organisation policy blocks this update",
                $"Group Policy or device management (Intune/MDM) prevents installing or updating {s.Name} on this PC.",
                [
                    "Do not try to bypass the policy.",
                    "Contact your IT department and ask them to approve or deploy this update.",
                    "If this is a personal PC, check Settings → Accounts → Access work or school for unexpected management.",
                ]),

            FailureCategory.NoSilentPackage => Make(
                "No automatic update source for this app",
                $"{s.Name} was found in the Windows app list (or a portable folder) but no package manager knows how to update it silently. You can update it manually.",
                [
                    $"Open {s.Name} and look for 'Check for updates' in its Help or About menu.",
                    s.OfficialSourceStep,
                    s.VerifySignatureStep,
                    $"Close {s.Name}, run the installer, then click Scan here to confirm the new version.",
                ]),

            FailureCategory.NoApplicableUpdate => Make(
                "No applicable update for this installation",
                $"The package source lists a newer version of {s.Name}, but none of its installers applies to how it is installed here (different architecture, scope or installer technology).",
                [
                    s.IsWinget ? $"Run: winget show --id {s.Id} --versions   to see what the source offers." : "Check the publisher's website for the right installer for your system.",
                    $"Optionally uninstall {s.Name} and reinstall the current version from the official source.",
                    s.OfficialSourceStep,
                ]),

            FailureCategory.PackageNotFound => Make(
                "Package no longer found in its source",
                $"The source that reported {s.Name} no longer has a matching package (renamed, removed, or the source index is stale).",
                [
                    s.IsWinget ? "Run: winget source update   then Scan again." : "Refresh the package source, then Scan again.",
                    s.OfficialSourceStep,
                ],
                transient: false),

            FailureCategory.AnotherInstallInProgress => Make(
                "Another installation is in progress",
                "Windows only allows one installer at a time. Another setup (Windows Update, another app) is still running.",
                [
                    "Wait for other installers or Windows Update to finish.",
                    "If nothing is visibly installing, restart Windows.",
                    s.RetryStep,
                ],
                transient: true),

            FailureCategory.DiskFull => Make(
                "Not enough free disk space",
                $"There is not enough space to download or install the update for {s.Name}.",
                [
                    "Free up space: Settings → System → Storage → Cleanup recommendations.",
                    "Empty the Recycle Bin and remove large unused files.",
                    s.RetryStep,
                ],
                links: [new("Storage settings", "ms-settings:storagesense")]),

            FailureCategory.RebootRequired => Make(
                "Restart required to finish",
                $"The update for {s.Name} was installed but needs a restart to complete (or a previous update is waiting for one).",
                ["Save your work.", "Restart Windows.", "Open AutoUpdater and click Scan to confirm the new version."],
                transient: false),

            FailureCategory.DependencyMissing => Make(
                "A required component is missing",
                $"{s.Name} depends on another package (a runtime or framework) that is missing or failed to install.",
                [
                    "Run Windows Update and install all pending updates.",
                    s.IsWinget ? $"Retry with: winget upgrade --id {s.Id} --exact   (winget installs declared dependencies)." : s.RetryStep,
                    "Check the publisher's system requirements and install any listed runtime from the official site.",
                ]),

            FailureCategory.SignatureInvalid => Make(
                "Installer signature could not be verified",
                $"The installer for {s.Name} is unsigned or its signature is invalid. It was not run.",
                [
                    "Do not run the installer.",
                    s.OfficialSourceStep,
                    s.VerifySignatureStep,
                ]),

            FailureCategory.WindowsUpdateServiceUnavailable => Make(
                "Windows Update service is not available",
                "Driver updates are delivered through the Windows Update service, which is stopped or disabled.",
                [
                    "Open Settings → Windows Update and click 'Check for updates' to start the service.",
                    "If it is disabled by policy, contact your IT department.",
                    "Restart Windows and Scan again.",
                ],
                links: [new("Windows Update", "ms-settings:windowsupdate")]),

            FailureCategory.DriverNotApplicable => Make(
                "This driver update does not apply to your device",
                $"Windows Update rejected the driver for {s.Name} as not applicable (hardware id or OS version mismatch).",
                DriverManualSteps(s)),

            FailureCategory.DeviceNotPresent => Make(
                ctx.Output?.Contains("not connected", StringComparison.OrdinalIgnoreCase) == true
                    ? $"{s.Name} is not connected"
                    : $"{s.Name} was not found on this PC",
                ctx.Output?.Contains("not connected", StringComparison.OrdinalIgnoreCase) == true
                    ? $"Windows still has a driver installed for {s.Name}, but the device is not connected right now (removed, unplugged or disabled hardware). This entry comes from the installed-driver list, not from a device that is currently in use."
                    : $"Windows Update is offering a driver for {s.Name}, but no connected device and no installed driver on this PC matches its hardware ID. This usually means the hardware was replaced or removed and Windows Update is matching an old record. Installing it would have no effect, so AutoUpdater does not select it.",
                [
                    "If you removed or replaced this hardware, you can safely ignore this entry.",
                    "To clean up old device records: open Device Manager (Win+X → Device Manager) → View → Show hidden devices. Greyed-out entries are disconnected devices; right-click one you no longer own → Uninstall device.",
                    "If you believe the device IS installed, reconnect or enable it, then click Scan again.",
                    "Windows Update usually stops offering drivers for absent hardware after its next checks; see Settings → Windows Update → Advanced options → Optional updates.",
                ],
                links: [new("Optional driver updates", "ms-settings:windowsupdate-optionalupdates")]),

            FailureCategory.PowerRequirementNotMet => Make(
                "Connect to AC power first",
                "Driver installs and firmware steps are blocked on battery to avoid a power loss mid-install.",
                ["Plug in the AC adapter.", "Wait until the battery is above the minimum level shown in Settings.", "Retry."]),

            FailureCategory.Cancelled => Make(
                "Cancelled",
                "The operation was cancelled before it finished. Nothing further was changed.",
                [s.RetryStep]),

            _ => Make(
                "The update did not complete",
                $"The update for {s.Name} stopped{(code is null ? string.Empty : $" with code {code}")}. The cause could not be identified automatically.",
                s.IsDriver ? DriverManualSteps(s) :
                [
                    "Click 'Copy diagnostics' and keep the text for reference.",
                    s.RetryStep,
                    s.OfficialSourceStep,
                    s.VerifySignatureStep,
                    $"Close {s.Name}, run the installer and follow its prompts.",
                ]),
        };

        var links = d.Links.Concat(s.SourceLinks).DistinctBy(l => l.Uri).ToList();
        return d with { Category = category, CodeDisplay = code, Stage = ctx.Stage, Links = links };
    }

    private static IReadOnlyList<string> DriverManualSteps(StepContext s) =>
    [
        "Create a restore point first (Settings → System → About → System protection → Create).",
        "Open Settings → Windows Update → Advanced options → Optional updates → Driver updates, and install the update for this device if listed.",
        $"Or open Device Manager (Win+X → Device Manager), right-click '{s.Name}' → Update driver → Search automatically.",
        s.DeviceVendorStep,
        "Restart Windows when the installer asks, then Scan again.",
    ];

    private static FailureDiagnosis Make(
        string title, string explanation, IReadOnlyList<string> steps,
        bool transient = false, bool elevate = false, bool closeApp = false, IReadOnlyList<RemediationLink>? links = null) => new()
    {
        Category = FailureCategory.Unknown, // replaced below
        Title = title,
        Explanation = explanation,
        Steps = steps.Where(x => !string.IsNullOrWhiteSpace(x)).ToList(),
        IsTransient = transient,
        SuggestElevation = elevate,
        SuggestCloseApp = closeApp,
        Links = links ?? [],
    };

    /// <summary>Item/source-specific phrases used inside step templates.</summary>
    private sealed partial class StepContext(FailureContext ctx)
    {
        public string Name { get; } = string.IsNullOrWhiteSpace(ctx.ItemName) ? "the application" : ctx.ItemName;

        public string Id { get; } = ctx.ItemId ?? ctx.ItemName;

        private string Src { get; } = (ctx.Source ?? string.Empty).ToLowerInvariant();

        public bool IsWinget => Src == "winget";

        public bool IsStore => Src is "msstore" or "microsoftstore" or "msix" or "appx";

        public bool IsChoco => Src is "choco" or "chocolatey";

        public bool IsScoop => Src == "scoop";

        public bool IsDriver => ctx.Kind == FailureItemKind.Driver;

        private bool HasWebHomepage => ctx.Homepage is { } h && (h.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || h.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

        public string RetryStep => IsWinget ? $"Click Retry, or run: winget upgrade --id {Id} --exact"
            : IsChoco ? $"Click Retry, or in an administrator terminal run: choco upgrade {Id} -y"
            : IsScoop ? $"Click Retry, or run: scoop update {Id}"
            : IsStore ? "Click Retry, or open Microsoft Store → Library → Get updates."
            : IsDriver ? "Click Retry, or install it from Settings → Windows Update → Optional updates."
            : "Click Retry.";

        public string OfficialSourceStep => IsStore
            ? $"Open {Name} in Microsoft Store (Library → Get updates) and update it there."
            : HasWebHomepage
                ? $"Download the latest version only from the official page: {ctx.Homepage}"
                : ctx.Publisher is { Length: > 0 } pub
                    ? $"Go to {pub}'s official website (type the address yourself or use a trusted bookmark; avoid download mirrors and ads) and download the latest {Name} installer."
                    : $"Download the latest {Name} installer only from the publisher's official website (avoid download mirrors and ads).";

        public string VerifySignatureStep => IsStore ? string.Empty
            : $"Before running it, right-click the installer → Properties → Digital Signatures and confirm the signer is {(ctx.Publisher is { Length: > 0 } p ? $"\"{p}\"" : "the expected publisher")}.";

        public string DeviceVendorStep => ctx.DeviceClass?.Equals("Display", StringComparison.OrdinalIgnoreCase) == true
            ? "For graphics, you can also use the GPU vendor's official driver page or app (NVIDIA, AMD or Intel), or your PC maker's support page."
            : "Or download the driver from your PC or motherboard manufacturer's official support page for your exact model.";

        public IEnumerable<RemediationLink> SourceLinks
        {
            get
            {
                if (IsStore)
                {
                    yield return new RemediationLink("Microsoft Store updates", "ms-windows-store://downloadsandupdates");
                    if (ctx.ItemId is { } id && StoreProductIdRegex().IsMatch(id))
                    {
                        yield return new RemediationLink("Open in Microsoft Store", $"ms-windows-store://pdp/?ProductId={id}");
                    }
                }

                if (IsDriver)
                {
                    yield return new RemediationLink("Optional driver updates", "ms-settings:windowsupdate-optionalupdates");
                }

                if (HasWebHomepage)
                {
                    yield return new RemediationLink("Official download page", ctx.Homepage!);
                }
            }
        }

        [GeneratedRegex(@"^[0-9A-Z]{12}$")]
        private static partial Regex StoreProductIdRegex();
    }
}
