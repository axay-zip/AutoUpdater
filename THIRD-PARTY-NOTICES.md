# Third-party notices

AutoUpdater's own source code is licensed under the MIT License (see `LICENSE`).
This file lists **every** third-party library, runtime, tool, binary, font, icon and reference used by or bundled with
the project. License texts that must accompany redistributed binaries are in the [`licenses/`](licenses/) folder and
are also copied into the installed app's `licenses` folder by the installer.

Legend — **Bundled**: shipped inside the installer / publish output. **Dependency**: restored from NuGet at build time
but not shipped. **Tool**: used to build, test or release; not shipped. **External**: invoked at runtime only if the
user already has it installed; not shipped.

`VERIFY` marks an item a maintainer must confirm before publishing (see the checklist in `README.md`).

## 1. Runtime libraries shipped with the app (Bundled)

| Name | Version | Used for | License | Project URL | License text in repo |
|---|---|---|---|---|---|
| .NET Runtime (Microsoft.NETCore.App, self-contained) | 10.0.x (LTS) — 10.0.15 at the time of writing; the exact patch is chosen by the SDK used to publish | Runs the app without a separately installed .NET | MIT | https://github.com/dotnet/runtime | `licenses/dotnet-runtime-LICENSE.txt`, `licenses/dotnet-runtime-THIRD-PARTY-NOTICES.txt` |
| Microsoft.WindowsAppSDK.WinUI (+ its dependencies Microsoft.WindowsAppSDK.Foundation, .InteractiveExperiences, .Base) | 2.7.0 | WinUI 3 UI framework and self-contained Windows App SDK runtime | Microsoft Software License Terms – Windows App SDK (**proprietary, not OSI open source**; see §5) | https://github.com/microsoft/WindowsAppSDK | `licenses/WindowsAppSDK-LICENSE.txt`, `licenses/WindowsAppSDK-NOTICE.txt` |
| Microsoft.Web.WebView2 (transitive dependency of WinUI) | 1.0.3719.77 | `WebView2Loader.dll` and projections, pulled in by WinUI (the app does not use WebView2 itself) | BSD-3-Clause-style Microsoft license (VERIFY exact SPDX identifier) | https://aka.ms/webview | `licenses/WebView2-SDK-LICENSE.txt`, `licenses/WebView2-SDK-NOTICE.txt` |
| CommunityToolkit.Mvvm | 8.4.2 | MVVM source generators (`ObservableProperty`, `RelayCommand`) | MIT | https://github.com/CommunityToolkit/dotnet | `licenses/CommunityToolkit-LICENSE.md`, `licenses/CommunityToolkit-ThirdPartyNotices.txt` |
| Microsoft.Extensions.DependencyInjection (+ .Abstractions) | 10.0.15 | Dependency injection container | MIT | https://github.com/dotnet/runtime | `licenses/dotnet-runtime-LICENSE.txt`, `licenses/Microsoft.Extensions-and-System.Management-THIRD-PARTY-NOTICES.txt` |
| Microsoft.Extensions.Logging (+ .Abstractions, Microsoft.Extensions.Options, Microsoft.Extensions.Primitives, System.Diagnostics.DiagnosticSource) | 10.0.15 | Logging abstractions used with the app's own file logger | MIT | https://github.com/dotnet/runtime | same as above |
| System.Management (+ System.CodeDom) | 10.0.15 | WMI/CIM queries (hardware inventory, drivers, restore point) | MIT | https://github.com/dotnet/runtime | same as above |
| System.Drawing.Common | 10.0.15 | Turns a Registry DisplayIcon (usually an .exe) into the icon shown on an app row | MIT | https://github.com/dotnet/runtime | `licenses/dotnet-runtime-LICENSE.txt` |
| C#/WinRT runtime (`WinRT.Runtime.dll`) | 2.3.1 (file version 2.3.1.54291) — comes with the .NET SDK Windows targeting | WinRT interop | MIT | https://github.com/microsoft/CsWinRT | covered by the MIT text in `licenses/dotnet-runtime-LICENSE.txt` (VERIFY: CsWinRT's own LICENSE has the same MIT terms) |
| Windows SDK .NET projection (`Microsoft.Windows.SDK.NET.dll`) | 10.0.19041.86 | C# projection of Windows APIs (PackageManager, Launcher, Clipboard) | MIT (VERIFY) | https://github.com/microsoft/CsWinRT | — |

## 2. Build-time dependencies (Dependency, not shipped)

| Name | Version | Used for | License | Project URL |
|---|---|---|---|---|
| Microsoft.Windows.SDK.BuildTools (+ Microsoft.Windows.SDK.BuildTools.MSIX) | 10.0.28000.3231 (MSIX 1.7.251221100) | `mt.exe`, `makepri.exe`, `signtool.exe` during build | Windows SDK license terms (**proprietary**) — https://aka.ms/WinSDKLicenseURL | https://www.nuget.org/packages/Microsoft.Windows.SDK.BuildTools |
| .NET SDK | 10.0.100 or later | Compiler, build, publish | MIT | https://github.com/dotnet/sdk |

## 3. Test-only dependencies (Dependency, not shipped)

| Name | Version | Used for | License | Project URL |
|---|---|---|---|---|
| xunit | 2.9.3 | Unit test framework | Apache-2.0 | https://github.com/xunit/xunit |
| xunit.runner.visualstudio | 3.1.5 | Test adapter for `dotnet test` | Apache-2.0 | https://github.com/xunit/visualstudio.xunit |
| Microsoft.NET.Test.Sdk | 18.12.0 | Test host | MIT | https://github.com/microsoft/vstest |

## 4. Tools (Tool, not shipped)

| Name | Version | Used for | License | Project URL |
|---|---|---|---|---|
| Inno Setup | 6.3 or later (7.1.1 was the latest release at the time of writing — VERIFY compatibility) | Builds the standalone installer. Its setup/uninstall stub is embedded in the generated `.exe` | Inno Setup License (permissive, custom — VERIFY) | https://jrsoftware.org/isinfo.php |
| actions/checkout | v7 | CI checkout | MIT | https://github.com/actions/checkout |
| actions/setup-dotnet | v6 | CI .NET SDK setup | MIT | https://github.com/actions/setup-dotnet |
| actions/upload-artifact | v7 | CI artifacts | MIT | https://github.com/actions/upload-artifact |
| GitHub CLI (`gh`, preinstalled on runners) | runner-provided | Creates GitHub releases | MIT | https://github.com/cli/cli |
| Chocolatey CLI (preinstalled on runners) | runner-provided | Installs Inno Setup in CI | Apache-2.0 | https://github.com/chocolatey/choco |
| Microsoft Visual C++ Redistributable (optional) | 14.x (2015–2022) | Only if built with `-IncludeVCRedist`; not committed | Microsoft Visual Studio redistributable license terms (**proprietary** — VERIFY) | https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist |

## 5. External programs invoked at runtime (External, not shipped)

| Name | Used for | License | Project URL |
|---|---|---|---|
| Windows Package Manager (`winget`, part of App Installer) | Discover and update apps from the `winget` and `msstore` sources | MIT (winget-cli) | https://github.com/microsoft/winget-cli |
| Chocolatey CLI (`choco`) | Optional provider | Apache-2.0 | https://github.com/chocolatey/choco |
| Scoop | Optional provider | VERIFY (check the LICENSE file in the Scoop repository) | https://github.com/ScoopInstaller/Scoop |
| Windows components (WMI/CIM, Windows Update Agent API, Windows.Management.Deployment, System Restore, `shutdown.exe`, `explorer.exe`) | Inventory, drivers, Store/MSIX packages, restore points, restart | Part of Windows (Microsoft Windows license) | https://learn.microsoft.com/windows/ |

## 6. Public data downloaded at runtime (not bundled)

| Data | Used for | License / terms | URL |
|---|---|---|---|
| CISA Known Exploited Vulnerabilities catalog | Flagging actively exploited CVEs | CC0 1.0 (stated in the cisagov/kev-data repository) | https://www.cisa.gov/known-exploited-vulnerabilities-catalog |
| NVD CVE API 2.0 | Affected version ranges for mapped apps | U.S. government data; notice "This product uses data from the NVD API but is not endorsed or certified by the NVD." shown in the app (VERIFY wording) | https://nvd.nist.gov/developers |
| LOLDrivers | Vulnerable/malicious driver hashes | Apache-2.0 — `licenses/LOLDrivers-LICENSE.txt` | https://www.loldrivers.io |
| Microsoft Lifecycle dates (`src/App.Security/Data/windows-lifecycle.json`) | Windows end-of-servicing warnings | Facts from public Microsoft documentation (VERIFY dates) | https://learn.microsoft.com/lifecycle/products/ |

## 7. Fonts, icons and images

| Name | Used for | License | Bundled? |
|---|---|---|---|
| Segoe UI Variable, Segoe Fluent Icons, Segoe MDL2 Assets | UI text and icon glyphs | Microsoft fonts shipped with Windows | **No** — referenced system fonts |
| Cascadia Mono (fallback: Consolas) | Version numbers and codes | Cascadia Code: SIL Open Font License 1.1; Consolas: Microsoft font shipped with Windows | **No** — referenced system fonts |
| App icon (`src/App.UI/Assets/AppIcon.ico/.png`) | Window, installer and shortcut icon | Original artwork created for this project (drawn by a script); MIT with the project | Yes (project's own) |
| UI preview images (`docs/preview/*.png`, `mockup.html`) | Documentation | Original, MIT with the project; contain placeholder data only | Repo only |

## 8. Code snippets and reference material

No source code was copied from other projects or websites. The following public documentation was used as a
**reference for facts** (constant values, API names), not copied:

| Reference | Used for | Where |
|---|---|---|
| winget-cli `returnCodes.md` (https://github.com/microsoft/winget-cli/blob/master/doc/windows/package-manager/winget/returnCodes.md) | WinGet `0x8A15xxxx` exit code meanings | `src/App.Diagnostics/KnownErrorCodes.cs` (some entries marked VERIFY) |
| Win32 / MSI / WinINet / Windows Update Agent error code documentation (learn.microsoft.com) | Error code meanings | `src/App.Diagnostics/KnownErrorCodes.cs` |
| Win32 API docs: `GetSystemPowerStatus`, `GetFirmwareType`, `GetSystemMetrics`, `GetDpiForWindow` | P/Invoke declarations written from the documented signatures | `src/App.Hardware/Interop/NativeMethods.cs`, `src/App.UI/MainWindow.xaml.cs` |
| Microsoft speculative-execution guidance (SpeculationControl / KB4074629), CNG algorithm ids, TBS API, X.509 ML-DSA OIDs (NIST CSOR) | Flag bits, algorithm names and OIDs written from public documentation | `src/App.Security/Interop`, `src/App.Security/Checks`, `src/App.Security/Pqc` |
| DMTF SMBIOS specification (System Enclosure chassis types) | Chassis type numbers | `src/App.Hardware/Profile/DeviceProfileClassifier.cs` |
| Windows Update Agent API, `SystemRestore.CreateRestorePoint` docs | COM ProgIDs, result codes, restore point type values | `src/App.Hardware/Drivers/*`, `src/App.Hardware/Inventory/SystemStateServices.cs` |

## 9. License impact summary

* **No copyleft dependencies**: nothing in this project is GPL, LGPL, AGPL or "non-commercial". You can license your
  own code under MIT and distribute binaries commercially or non-commercially.
* **WebView2 SDK files** are under a permissive BSD-style license: keep `licenses/WebView2-SDK-LICENSE.txt` with the app.
* **Proprietary Microsoft components** (Windows App SDK runtime, Windows SDK build tools, optional VC++
  redistributable): these are free to redistribute **with your application** under Microsoft's terms,
  but they are not open source. Practical effects: keep their license/notice files with the app (the installer does
  this), do not modify or reverse-engineer those binaries, and read the "distributable code" section of
  `licenses/WindowsAppSDK-LICENSE.txt` (VERIFY that your use matches it). Your MIT license does not apply to them.
* **Apache-2.0** test/tool dependencies are not redistributed, so no NOTICE obligations arise from them.
