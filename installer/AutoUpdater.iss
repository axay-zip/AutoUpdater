; -----------------------------------------------------------------------------
; AutoUpdater - standalone offline installer (Inno Setup script)
;
; Input : a self-contained publish folder (artifacts\publish\win-<arch>) that already
;         contains the .NET runtime and the Windows App SDK runtime
;         (SelfContained=true + WindowsAppSDKSelfContained=true).
; Output: artifacts\installer\AutoUpdater-Setup-<version>-<arch>.exe
;
; Build : installer\build-installer.ps1   (or:  ISCC.exe /DAppVersion=0.1.0 /DArch=x64 installer\AutoUpdater.iss)
; Optional: /DIncludeVCRedist bundles installer\redist\vc_redist.<arch>.exe (see installer\redist\README.md).
;
; Written for Inno Setup 6.3+ (uses "x64compatible"). VERIFY with the Inno Setup major version you install.
; -----------------------------------------------------------------------------

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif

#define AppName "AutoUpdater"
#define AppExe "AutoUpdater.exe"
#define PublishDir "..\artifacts\publish\win-" + Arch

[Setup]
; Generated once for this project. Keep it stable across releases so upgrades replace the previous install.
AppId={{6F0D4C7E-3B9A-4E62-9C1F-8A27D5B4E3A1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=AutoUpdater contributors
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=AutoUpdater-Setup-{#AppVersion}-{#Arch}
SetupIconFile=..\src\App.UI\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExe}
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Machine-wide install by default; the user may choose a per-user install (no admin) in the dialog.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
; Windows 10 1809 or later.
MinVersion=10.0.17763
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Everything the app needs: AutoUpdater.exe, .NET runtime, Windows App SDK runtime, resources.pri, Data\bios-vendors.json ...
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"
Source: "..\licenses\*"; DestDir: "{app}\licenses"; Flags: recursesubdirs
#ifdef IncludeVCRedist
Source: "redist\vc_redist.{#Arch}.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
#endif

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
#ifdef IncludeVCRedist
Filename: "{tmp}\vc_redist.{#Arch}.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "Installing Microsoft Visual C++ runtime..."; Check: VCRedistNeeded; Flags: waituntilterminated
#endif
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Only the transient elevation hand-off folder is removed. Settings and logs are kept (delete
; %LocalAppData%\AutoUpdater and %ProgramData%\AutoUpdater manually for a full cleanup).
Type: filesandordirs; Name: "{localappdata}\AutoUpdater\elevation"

[Code]
#ifdef IncludeVCRedist
// VC++ 2015-2022 runtime detection. VERIFY the registry key name for arm64 on your target systems.
function VCRedistNeeded: Boolean;
var
  Installed: Cardinal;
begin
  Result := not (RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\{#Arch}', 'Installed', Installed) and (Installed = 1));
end;
#endif
