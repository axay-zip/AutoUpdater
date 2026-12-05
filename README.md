# AutoUpdater

**AutoUpdater** is an open-source Windows utility (C# / WinUI 3) that audits and updates installed software from
every common source, finds outdated or problematic drivers, explains **why** an update failed with step-by-step
manual fixes, shows a complete hardware/system inventory, and gives **informational-only** BIOS/UEFI guidance.
It adapts its layout and safety checks to the device: **Laptop, Desktop, Virtual Machine or Gaming Handheld**.

![Desktop dashboard preview](docs/preview/preview-desktop.png)

| Handheld layout | Virtual machine layout |
|---|---|
| ![Handheld](docs/preview/preview-handheld.png) | ![VM](docs/preview/preview-vm.png) |

> Preview images are design mockups with placeholder data.

## Features

* **One list for every app source**: WinGet (`winget` and `msstore` sources), Microsoft Store / Appx / MSIX
  (including App Installer-fed MSIX updates), Registry uninstall entries (HKLM 64/32-bit, HKCU), portable app
  folders, and Chocolatey / Scoop when installed. Duplicates are merged; each row shows a source badge, current →
  available version, update method and eligibility.
* **Update engine**: selective updates or *Update all*, live progress (download %, verify, install), cancellation,
  exit-code capture, automatic retry of transient network failures, exclusion and pin lists, and **dry-run**.
* **Drivers**: inventory via WMI/PnP (`Win32_PnPSignedDriver`), problem devices (Device Manager error codes),
  driver updates from Windows Update Agent, profile-based priorities, optional System Restore point,
  power checks, reboot-required detection and a confirmed restart prompt. Every driver row shows **where the
  information comes from** (installed driver via WMI, Windows Update offer, scan times) and whether the device is
  connected; Windows Update offers for hardware that is not on the PC are listed but never selected.
* **Failure diagnostics**: a `FailureDiagnosticEngine` turns exit codes, HRESULTs and tool output into a plain-language
  reason (network/proxy/TLS, hash mismatch, app running, interactive installer, permission/UAC, Store/App Installer
  missing or policy-blocked, no silent package, …) plus numbered manual steps tailored to the app or driver —
  shown in an inline drawer, never just a raw code.
* **System information**: Windows Update status tile (pending updates, restart required, last check — click to open
  Settings › Windows Update), OS edition/build/architecture, CPU, RAM size/speed, GPU/VRAM, drives and free space,
  motherboard, BIOS/UEFI version and date, battery health, Secure Boot and virtualization status.
* **BIOS advisor (informational only)**: compares firmware with optional reference data, explains what updates
  typically fix, links to the vendor's official support portal and lists safe preparation and flashing steps.
  **The app never downloads or flashes firmware.**
* **Form-factor adaptive**: auto-detects Laptop / Desktop / VM (Hyper-V, VMware, VirtualBox, QEMU/KVM, Xen,
  Parallels) / Handheld, with a diagnostic override. Handheld mode uses large touch tiles, top navigation and
  gamepad controls; VM mode hides physical-hardware tiles and prioritizes guest tools.
* **Security check**: maps public vulnerability data — CISA Known Exploited Vulnerabilities, the NVD, LOLDrivers and
  Windows Update — to the apps, drivers, Windows build and CPU on this PC. Findings show severity, whether they are
  **actively exploited** or **running right now**, how confident the match is, and an Update button or manual steps.
  Your app list is never uploaded. See [docs/security-checks.md](docs/security-checks.md).
* **Post-quantum readiness**: checks Windows ML-KEM/ML-DSA support, browsers, SSH, bundled OpenSSL, .NET/Java
  runtimes, certificates and the TPM, and gives a readiness score with recommendations.
* **Select all / Update selected** on the Dashboard, Apps and Drivers lists, and a **Light / Dark / System theme**
  setting (Settings › Appearance).
* **Safe by design**: runs as a standard user and asks for UAC only for privileged tasks through an allow-listed
  elevated worker; no shell commands; redacted, rotating logs.
* **Standalone installer**: self-contained .NET + Windows App SDK runtime; installs and runs offline.

## Requirements

**To run (end users):** Windows 10 version 1809 or later, or Windows 11, on x64 or ARM64. No other prerequisites.
For app updates, *App Installer* (winget) from Microsoft Store is recommended; it is included in current Windows.

**To build (developers):**

* .NET SDK **10.0.100 or later** — the app targets .NET 10 LTS (see [docs/building.md](docs/building.md#choosing-the-net-version))
* Inno Setup 6.3+ (only to build the installer)
* Optional: Visual Studio 2022/2026 with the *Windows application development* workload

## Installation

1. Download `AutoUpdater-Setup-<version>-x64.exe` (or `-arm64.exe`) from the GitHub **Releases** page.
2. Optionally compare its SHA-256 with `SHA256SUMS.txt`: `Get-FileHash .\AutoUpdater-Setup-<version>-x64.exe`.
3. Run the installer. Choose *install for all users* (needs admin) or *only for me*.
4. Start **AutoUpdater** from the Start menu.

## Build from source

```powershell
git clone https://github.com/<your-account>/AutoUpdater.git
cd AutoUpdater
dotnet test src/App.Tests/App.Tests.csproj
dotnet build src/App.UI/App.UI.csproj -p:Platform=x64
.\src\App.UI\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\AutoUpdater.exe
```

Standalone installer (self-contained publish + Inno Setup) for both architectures:

```powershell
.\installer\build-installer.ps1 -Version 0.1.0
# -> artifacts\installer\AutoUpdater-Setup-0.1.0-x64.exe, ...-arm64.exe, SHA256SUMS.txt
```

Full guide, release workflow and the clean-VM verification checklist: [docs/building.md](docs/building.md).

## How to run it

* Launch AutoUpdater. It detects the device profile and runs a scan automatically.
* **Dashboard** shows tiles (apps outdated, drivers pending, system health, BIOS status), pending items and the
  remediation drawer. **Apps** and **Drivers** have search/filters and selective updates.
* Keyboard: `F5` scan, `Ctrl+PgUp/PgDn` switch section. Gamepad: `A` open, `B` back, `Y` update all, `X` scan,
  `LB/RB` switch section.

## Configuration

Settings live in `%LocalAppData%\AutoUpdater\settings.json` and are edited on the **Settings** page
(dry-run, profile override, Chocolatey/Scoop, retries, minimum battery, restore point, exclusions, pins,
portable folders, BIOS catalog, log level).

AutoUpdater needs **no secrets**. Optional environment variables (see [`.env.example`](.env.example)):

| Variable | Purpose | Default |
|---|---|---|
| `AUTOUPDATER_DRY_RUN` | `true` = simulate all changes | `false` |
| `AUTOUPDATER_PROFILE` | Force `Desktop`, `Laptop`, `VirtualMachine` or `Handheld` | auto-detect |
| `AUTOUPDATER_LOG_LEVEL` | `Debug`, `Information`, `Warning`, `Error` | `Information` |
| `AUTOUPDATER_BIOS_CATALOG` | Path to a BIOS reference JSON ([sample](docs/samples/bios-reference.sample.json)) | none |
| `AUTOUPDATER_DISABLE_CHOCOLATEY` / `AUTOUPDATER_DISABLE_SCOOP` | Skip these providers | `false` |
| `AUTOUPDATER_NVD_API_KEY` | Optional free NVD API key (faster vulnerability lookups). Secret: environment only, never saved or logged | unset |
| `AUTOUPDATER_DATA_DIR` | Use another data folder instead of `%LocalAppData%\AutoUpdater` | — |
| `SIGNING_CERT_PATH`, `SIGNING_CERT_PASSWORD`, `SIGNING_TIMESTAMP_URL` | Build-time code signing only | unset (no signing) |
| `ISCC` | Path to the Inno Setup compiler if not found automatically | auto |

Logs: `%LocalAppData%\AutoUpdater\logs` (UI) and `%ProgramData%\AutoUpdater\logs` (elevated tasks); rotated at 5 MB,
10 files kept, personal data redacted.

## Usage example

Preview what would be updated without changing anything, on a simulated handheld layout:

```powershell
$env:AUTOUPDATER_DRY_RUN = "true"
$env:AUTOUPDATER_PROFILE = "Handheld"
& "$env:ProgramFiles\AutoUpdater\AutoUpdater.exe"
```

Then press **Y** (or *Update all apps*): every selected app shows *Dry-run OK* and nothing is installed. When an
update really fails — for example because the app is open — select the row to read the reason, follow the numbered
steps, and press **Retry** (or **Retry with installer window**).

## Project structure

```
src/            Visual Studio solution: App.Core, App.Diagnostics, App.Providers, App.Hardware, App.Security, App.UI, App.Tests
installer/      Inno Setup script, build-installer.ps1, optional redistributables folder
.github/        CI (build + tests) and release (installers + GitHub Release) workflows
docs/           architecture, design guidelines, device flows, troubleshooting, build guide, UI previews, samples
licenses/       license/notice texts of bundled third-party components
```

## Documentation

* [Architecture](docs/architecture.md) — projects, MVVM data flow, update engine, elevation model, logging
* [Device-type flows & adaptation matrix](docs/device-flows.md)
* [Metro / WinUI design guidelines](docs/design-guidelines.md)
* [Build, package & verify](docs/building.md)
* [Security checks & PQC readiness](docs/security-checks.md)
* [Troubleshooting](docs/troubleshooting.md)

## Acknowledgements

AutoUpdater is built on these open-source projects and Microsoft components (full list with versions and licenses in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)):

* [.NET](https://github.com/dotnet/runtime) — runtime, `Microsoft.Extensions.*`, `System.Management` (MIT)
* [Windows App SDK / WinUI 3](https://github.com/microsoft/WindowsAppSDK) — UI framework (Microsoft license)
* [.NET Community Toolkit – MVVM](https://github.com/CommunityToolkit/dotnet) (MIT)
* [C#/WinRT](https://github.com/microsoft/CsWinRT) (MIT)
* [Windows Package Manager (winget-cli)](https://github.com/microsoft/winget-cli) (MIT) — invoked, not bundled
* [Chocolatey](https://github.com/chocolatey/choco) (Apache-2.0) and [Scoop](https://github.com/ScoopInstaller/Scoop) — optional, invoked if installed
* [xUnit.net](https://github.com/xunit/xunit) (Apache-2.0) — tests
* [Inno Setup](https://jrsoftware.org/isinfo.php) — installer builder
* Vulnerability data: [CISA KEV](https://www.cisa.gov/known-exploited-vulnerabilities-catalog) (CC0 1.0),
  [NVD](https://nvd.nist.gov) (this product uses data from the NVD API but is not endorsed or certified by the NVD),
  [LOLDrivers](https://www.loldrivers.io) (Apache-2.0) — downloaded at runtime, not bundled
* [GitHub Actions](https://github.com/actions) — `checkout`, `setup-dotnet`, `upload-artifact` (MIT)

## License

MIT for this project's own code — see [LICENSE](LICENSE). Third-party components keep their own licenses — see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and [licenses/](licenses/).

## Publishing checklist (verify manually before making the repository public)

- [ ] Replace `[YOUR NAME OR ORGANIZATION]` in `LICENSE` and `<your-account>` in this README and `docs/building.md`.
- [ ] Re-check every `VERIFY` in `THIRD-PARTY-NOTICES.md`, `src/App.Diagnostics/KnownErrorCodes.cs` (winget codes),
      `src/App.Hardware/Data/bios-vendors.json` (entries with `"verify": true`) and `installer/AutoUpdater.iss`.
- [ ] Read the Windows App SDK license terms (`licenses/WindowsAppSDK-LICENSE.txt`) and confirm redistribution fits your use.
- [ ] Confirm the Inno Setup license and that the script compiles with the Inno Setup version you use (6.3+ / 7.x).
- [ ] Confirm the Windows 10 versions you support are on the .NET 10 supported-OS list, and plan to re-release when
      .NET 10 security patches ship.
- [ ] Security check: confirm the NVD attribution wording on https://nvd.nist.gov/developers/terms-of-use, the dates in
      `src/App.Security/Data/windows-lifecycle.json` and the PQC thresholds in `src/App.Security/Pqc/PqcRules.cs`.
- [ ] Only add entries to `src/App.Security/Data/cpe-map.json` after checking the ID exists in NVD and that the version
      Windows reports uses the same numbering as NVD.
- [ ] Run the clean-VM checklist in `docs/building.md` (offline install, x64 and ARM64, VM detection, dry-run, UAC paths).
- [ ] Test on real laptop / handheld hardware (power gate, battery tile, gamepad navigation).
- [ ] Decide whether to code-sign; unsigned installers show SmartScreen warnings.
- [ ] Confirm the GitHub Actions versions (`checkout@v7`, `setup-dotnet@v6`, `upload-artifact@v7`) are still current.
- [ ] Make sure no local logs, `settings.json`, certificates or `.env` files are committed (`git status` before pushing).