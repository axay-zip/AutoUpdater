# Build, package & verify

From `git clone` to a tested standalone installer.

## 1. Prerequisites (developer machine only)

| Tool | Version | Notes |
|---|---|---|
| Windows | 10 1809+ or 11, x64 or ARM64 | |
| .NET SDK | **10.0.100 or later** (see `global.json`, rolls forward) | Target framework is `net10.0` (.NET 10 LTS) |
| Git | any recent | |
| Inno Setup | 6.3 or later | Only for building the installer (`ISCC.exe`). VERIFY compatibility if you install Inno Setup 7 |
| Visual Studio 2022/2026 (optional) | with ".NET desktop development" + "Windows application development" | Only for designer/debugger; the CLI is enough |

End users need **nothing**: the installer is self-contained.

## 2. Clone and build

```powershell
git clone https://github.com/<your-account>/AutoUpdater.git
cd AutoUpdater
dotnet restore src/AutoUpdater.sln -p:Platform=x64
dotnet test src/App.Tests/App.Tests.csproj
dotnet build src/App.UI/App.UI.csproj -c Debug -p:Platform=x64
```

Run it:

```powershell
.\src\App.UI\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\AutoUpdater.exe
```

Debug builds are framework-dependent and use the .NET 10 runtime installed with the SDK
(`dotnet --list-runtimes` should show `Microsoft.NETCore.App 10.0.x`). The published build needs nothing installed.

Try the other layouts without special hardware:

```powershell
$env:AUTOUPDATER_PROFILE = "Handheld"   # or VirtualMachine / Laptop / Desktop
$env:AUTOUPDATER_DRY_RUN = "true"       # simulate all changes
.\src\App.UI\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\AutoUpdater.exe
```

## 3. Self-contained publish

`App.UI.csproj` sets `WindowsPackageType=None` (unpackaged) and `WindowsAppSDKSelfContained=true`; the publish
profiles add `SelfContained=true` and ReadyToRun:

```powershell
dotnet publish src/App.UI/App.UI.csproj -c Release -p:Platform=x64   -p:PublishProfile=win-x64
dotnet publish src/App.UI/App.UI.csproj -c Release -p:Platform=ARM64 -p:PublishProfile=win-arm64
```

Output: `artifacts/publish/win-x64/` and `artifacts/publish/win-arm64/` (~280 MB each; contains `coreclr.dll`,
`Microsoft.ui.xaml.dll`, `resources.pri`, `Data/bios-vendors.json`, `AutoUpdater.exe`).

## 4. Standalone installer

```powershell
.\installer\build-installer.ps1                     # tests + both architectures, version 0.1.0
.\installer\build-installer.ps1 -Arch x64 -Version 1.0.0
```

Output: `artifacts/installer/AutoUpdater-Setup-<version>-<arch>.exe` and `SHA256SUMS.txt`.

Optional:

* `-IncludeVCRedist` bundles `installer/redist/vc_redist.<arch>.exe` (see `installer/redist/README.md`).
* Code signing: set `SIGNING_CERT_PATH`, `SIGNING_CERT_PASSWORD`, `SIGNING_TIMESTAMP_URL` (see `.env.example`).
  Unsigned installers trigger SmartScreen warnings.

## 5. Release through GitHub Actions

* `ci.yml` – every push/PR: restore, unit tests, build x64 + ARM64.
* `release.yml` – push a tag such as `v0.1.0`: builds both installers, uploads them as artifacts and creates a
  GitHub Release with the installers and checksums. Optional secrets: `SIGNING_CERT_BASE64`,
  `SIGNING_CERT_PASSWORD`, `SIGNING_TIMESTAMP_URL`.

```powershell
git tag v0.1.0
git push origin v0.1.0
```

The tag version (without the leading `v`) must match `<Version>` in `src/Directory.Build.props`. That value is what
the title bar shows and what the in-app upgrade compares against. The release assets the upgrade looks for are
`AutoUpdater-Setup-<version>-x64.exe`, `AutoUpdater-Setup-<version>-arm64.exe` and `SHA256SUMS.txt`.

## Version

Bump `src/Directory.Build.props` `<Version>` before tagging. `IncludeSourceRevisionInInformationalVersion` is false
so the window shows `1.2.3` and not a git hash. Installers pass the same version to Inno Setup (`AppVersion`).

## 6. Verification checklist (do this on a clean VM)

Use a fresh Windows 10 1809+ and a Windows 11 VM (Hyper-V "Quick Create" or similar) **without** the .NET SDK,
.NET runtime or Windows App SDK installed. Disconnect the network for step 2 to prove offline install.

1. Copy `AutoUpdater-Setup-<v>-x64.exe` to the VM. Check `Get-FileHash` against `SHA256SUMS.txt`.
2. Offline: run the installer → per-machine and per-user installs both complete; app starts from the Start menu.
3. The app detects **Virtual Machine** and shows the "Running as a … guest" banner; the BIOS tile is replaced by Guest tools.
4. Reconnect the network → Scan: winget/Store/Registry apps listed; providers that are absent (Chocolatey/Scoop) are silently skipped.
5. Enable **Dry-run** → Update all → every row shows "Dry-run OK", nothing changes (`winget list` unchanged).
6. Disable dry-run → update one small app (e.g. a placeholder test package you choose) → progress, then "Updated".
7. Failure path: open the app you are updating, then update it → "is running — files are locked" with numbered steps.
8. Drivers page: Install a pending driver (if offered) → UAC prompt → restore point → result; decline UAC once → "Administrator permission was declined".
9. Profile override → Handheld: top navigation, large tiles, gamepad hints; LB/RB switch sections.
10. Security page (online): after the scan the check completes, the Data sources banner shows CISA KEV, NVD and LOLDrivers
    with today's time, findings open with details/steps, and the Post-quantum readiness tab shows a score and cards.
11. Security page (offline): disconnect the network and press **Check now** → it still completes using the cached data and the
    banner says "Offline: using the copy from …"; with Settings › "Look up installed app versions in NVD" off, no NVD lookups run.
12. Check logs in `%LocalAppData%\AutoUpdater\logs` contain no user name, e-mail, full user profile path or NVD API key.
13. Uninstall from Settings → Apps → the install folder is removed; settings, logs and the security cache remain by design.
14. Repeat 1–3 for `-arm64` on an ARM64 device or VM.

## Choosing the .NET version

The solution targets **.NET 10 (LTS)** — `src/Directory.Build.props`:

```xml
<AppTargetFramework>net10.0</AppTargetFramework>
```

.NET 8 and .NET 9 reached end of support on 2026-11-10, so they were not used. `Microsoft.Extensions.*` and
`System.Management` are pinned to the matching 10.0.x servicing release in `src/Directory.Packages.props`.
Because the app is self-contained, every release bundles the .NET 10 patch of the SDK that published it:
rebuild and re-release when Microsoft ships .NET 10 security updates (Patch Tuesday). VERIFY that the Windows 10
versions you want to support are still on the .NET 10 supported-OS list
(https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md).
