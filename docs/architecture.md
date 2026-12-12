# Architecture

AutoUpdater is a C# / WinUI 3 (Windows App SDK) desktop app built with MVVM (`CommunityToolkit.Mvvm`).
Everything that discovers, updates, diagnoses or inspects hardware lives in plain class libraries that do not
reference WinUI, so it can be unit-tested and reused (for example by a future CLI).

## Solution layout

```
src/
  AutoUpdater.sln
  Directory.Build.props      shared settings (target framework in ONE place: AppTargetFramework)
  Directory.Packages.props   central, pinned NuGet versions
  App.Core/                  models, interfaces, orchestration, settings, logging, elevation protocol
  App.Diagnostics/           FailureDiagnosticEngine (+ known error codes, remediation catalog)
  App.Providers/             ISoftwareProvider implementations: WinGet, Appx/Store, Registry, Chocolatey, Scoop, Portable
  App.Hardware/              device profile, hardware inventory, drivers (PnP + Windows Update Agent), power, restore point, BIOS advisor
  App.Security/              vulnerability matching (CISA KEV, NVD, LOLDrivers, Windows Update) and PQC readiness probes
  App.UI/                    WinUI 3 shell: views, view models, coordinators, styles (assembly: AutoUpdater.exe)
  App.Tests/                 xUnit tests for Core, Diagnostics, Providers and Hardware logic
```

```mermaid
flowchart LR
  UI[App.UI<br/>WinUI 3 + MVVM] --> Core[App.Core]
  UI --> Diag[App.Diagnostics]
  UI --> Prov[App.Providers]
  UI --> HW[App.Hardware]
  UI --> Sec[App.Security]
  Sec --> Core
  Diag --> Core
  Prov --> Core
  HW --> Core
  Tests[App.Tests] --> Core & Diag & Prov & HW
```

Dependency rule: **only `App.UI` knows about WinUI**. `App.Core` has no Windows-specific package references;
`App.Providers` / `App.Hardware` target `net10.0-windows10.0.19041.0` for WinRT/WMI/registry APIs.

## Key abstractions (App.Core)

| Interface | Implementations | Purpose |
|---|---|---|
| `ISoftwareProvider` | `WinGetProvider`, `AppxStoreProvider`, `RegistryProvider`, `ChocolateyProvider`, `ScoopProvider`, `PortableAppsProvider` | Discover installed apps, report updates, apply updates |
| `IDriverProvider` | `WindowsDriverProvider` | Enumerate drivers (WMI `Win32_PnPSignedDriver`), problem devices, Windows Update driver offers, install |
| `IFailureDiagnosticEngine` | `FailureDiagnosticEngine` | Root-cause classification + plain-language explanation + numbered manual steps |
| `IDeviceProfileDetector` | `DeviceProfileDetector` (+ pure `DeviceProfileClassifier`) | Laptop / Desktop / VM / Handheld |
| `IHardwareInventoryService` | `HardwareInventoryService` | OS, CPU, RAM, GPU, storage, board, BIOS/UEFI, battery, virtualization |
| `ISecurityScanner` | `SecurityScanner` | Vulnerability findings + PQC readiness checks (see docs/security-checks.md) |
| `IBiosAdvisor` | `BiosAdvisor` | **Informational-only** firmware guidance |
| `IElevationService` | `ElevationService` | Runs allow-listed privileged tasks through UAC |
| `IProcessRunner` | `ProcessRunner` | Runs external tools without a shell, with streaming output, timeout and cancellation |

Unified software model: `SoftwareItem` (Name, Publisher, CurrentVersion, AvailableVersion, Source + badge,
UpdateMethod, Eligibility, ProviderName, Homepage, AlsoSeenIn).

## Data flow (MVVM)

```mermaid
sequenceDiagram
  participant V as View (XAML, x:Bind)
  participant VM as ViewModel
  participant C as Scan/UpdateCoordinator
  participant O as SoftwareUpdateOrchestrator
  participant P as ISoftwareProvider(s)
  participant D as FailureDiagnosticEngine
  V->>VM: Command (Scan / Update all)
  VM->>C: ScanAllAsync / UpdateAppsAsync
  C->>O: ScanAsync (Task.Run, off UI thread)
  O->>P: DiscoverAsync (in parallel)
  O-->>C: merged SoftwareScanResult (exclusions/pins applied)
  C->>O: UpdateAsync(items, IProgress)
  O->>P: UpdateAsync (sequential, retry transient)
  P-->>O: ProviderOperationResult (exit code, output, stage)
  O->>D: Diagnose(FailureContext) on failure
  O-->>C: UpdateResult + FailureDiagnosis
  C-->>VM: AppState rows updated (progress via IProgress on UI thread)
  VM-->>V: INotifyPropertyChanged
```

* `AppState` (singleton) holds the latest scan results and the shared row view models, so Dashboard, Apps and
  Drivers pages show the same live progress and diagnoses.
* All long work runs off the UI thread (`Task.Run`), progress comes back through `Progress<T>` created on the UI thread.

## Update engine

* **Discovery**: providers run in parallel and the UI is updated as each one finishes, so Registry and Store
  rows appear before winget does. A provider that is not installed returns `IsAvailable = false`;
  a provider that throws becomes a `ProviderStatus` with a diagnosis (never a crash). WinGet implements
  `IIncrementalDiscoverer`: it runs `winget upgrade` first and publishes those rows, then `winget list`.
  The two winget processes stay one after the other because winget locks its source database.
* **Merge**: `SoftwareCatalogMerger` normalizes names (strips versions, architecture tags, punctuation) so the
  same app reported by the Registry and by winget becomes one row; the entry that can apply an update wins.
* **Execution**: sequential (installers rarely tolerate parallel runs), `CancellationToken` everywhere,
  live `UpdateProgress` (download %, verify, install), exit-code capture, `RetryPolicy` with exponential backoff
  for failures the engine marks `IsTransient`, and exclusion/pin checks right before running.
* **Queue (UI)**: `UpdateCoordinator` serialises update batches with a semaphore. Requests made while an update runs are
  queued (rows show "Queued"); rows already queued or updating are skipped so nothing installs twice; one shared
  cancellation token lets Cancel stop the running batch and clear the queue. `AppState.IsScanning` and
  `AppState.IsUpdating` are separate, so Update buttons stay usable during updates while Scan waits.
* **Dry-run**: the orchestrator, driver install and restore point all short-circuit and log "would do X".

### WinGet integration choice

The provider uses the winget CLI in a structured, non-interactive way (`--disable-interactivity`,
`--accept-source-agreements`, explicit `--id --exact --source`) and a fixed-width table parser that handles
localized headers, wide characters, spinner artefacts and the "explicit targeting" (pinned) table.
The WinGet COM API (`Microsoft.WindowsPackageManager.ComInterop`) is a possible future provider; it was not used
because its activation from unpackaged, non-elevated apps varies between App Installer versions.

## Scan speed

`ScanCoordinator` starts hardware inventory, the software providers and the driver scan together. It does **not**
start the Windows Update *software* search until the driver search has returned. Windows Update runs one search at
a time, so two overlapping searches (`Type='Driver'` inside the driver provider, and `Type='Software'` for the
status tile) only queue behind each other and hold the whole window.

Each finished part is published on its own (apps, then drivers, then Windows Update status). The dashboard shows
that as four stage lines. A cancelled or failed part leaves whatever was already shown.

The last **completed** scan is written to `%LocalAppData%\AutoUpdater\scan-cache.json` (schema version 1). The next
launch paints that file immediately, then refreshes. A partial result is not allowed to replace a saved list with
a shorter one. Corrupt or unknown-schema files are ignored.

## Version and self-upgrade

`Directory.Build.props` sets `<Version>` for every project. `AppVersionInfo` reads that assembly version and the
title bar and Settings show it as `major.minor.build` (git metadata is excluded).

Settings › AutoUpdater updates stores a GitHub repository as `owner/name` (`UpdateRepository`, or
`AUTOUPDATER_UPDATE_REPOSITORY`). On launch, and when **Check for updates** is pressed, the app calls
`GET https://api.github.com/repos/{owner}/{name}/releases/latest` and looks for:

* `AutoUpdater-Setup-<version>-x64.exe` or `-arm64.exe`, matching this process
* `SHA256SUMS.txt` in the same release

Both URLs must be `https://github.com/{owner}/{name}/releases/download/...`. The installer is streamed to
`%LocalAppData%\AutoUpdater\updates\`, hashed while it downloads, and deleted if it does not match the checksum
or is larger than 500 MB. Pre-release tags (`v1.2.0-beta`) are ignored. A matching file is started with
`/ALLUSERS` or `/CURRENTUSER` (whichever matches the current install folder) and `/NORESTART`, then this process
exits so Inno Setup can replace it. Dry-run verifies the file and does not launch it. An empty repository
disables the check.

## Elevation model

```mermaid
flowchart LR
  UI["AutoUpdater.exe (standard user, asInvoker)"] -- "writes request JSON to %LocalAppData%\AutoUpdater\elevation" --> F[(request file)]
  UI -- "ShellExecute runas: AutoUpdater.exe --elevated-task file" --> UAC{UAC prompt}
  UAC -- Yes --> W["AutoUpdater.exe (elevated worker, no UI)"]
  W -- "validate path + operation + arguments" --> H[Allow-listed handler]
  H --> R[(result JSON)]
  UAC -- No --> E["ERROR_CANCELLED -> UacDeclined diagnosis"]
```

* The manifest is `asInvoker`; scanning (winget list/upgrade, WMI, registry, Windows Update search) runs unelevated.
* Only three privileged operations exist: `CreateRestorePoint`, `InstallDriverUpdates`, `ChocolateyUpgrade`.
  Each validates its arguments (GUIDs, strict id regex, plain-text description). There is no
  "run arbitrary command" path and no shell is ever used.
* winget handles its own per-installer elevation prompts for machine-scope packages.

## Logging

`RotatingFileLoggerProvider` (no third-party dependency) writes daily files with size rotation (5 MB) and
retention (10 files):

* user session: `%LocalAppData%\AutoUpdater\logs\autoupdater-YYYYMMDD.log`
* elevated worker: `%ProgramData%\AutoUpdater\logs\autoupdater-elevated-YYYYMMDD.log`

Every line passes through `LogRedactor` (user profile paths, user name, machine name, e-mail addresses,
`password=/token=/apikey=` values, bearer tokens). "Copy diagnostics" uses the same redactor.

## Safety rules enforced in code

* BIOS/UEFI: `BiosAdvisor` only produces text; there is no firmware download or flash code anywhere.
* Drivers: power gate (`PreUpdateGate`) on laptops/handhelds, optional restore point, Windows Update drivers only,
  license-terms (EULA) updates are never auto-accepted.
* Hash mismatches are never bypassed; remediation steps tell the user not to bypass them either.
