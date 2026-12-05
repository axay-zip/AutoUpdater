# Optional redistributables

The app is published **self-contained**: the .NET runtime and the Windows App SDK runtime are copied next to
`AutoUpdater.exe`, so the installer works offline without any prerequisite.

The Visual C++ runtime is normally **not** required (VERIFY for the Windows App SDK version you ship by
testing the installer on a clean Windows 10 1809 VM — see `docs/building.md`). If your testing shows it is
needed:

1. Download the official Microsoft Visual C++ 2015–2022 Redistributable for each architecture from Microsoft
   (`vc_redist.x64.exe`, `vc_redist.arm64.exe`) and place them in this folder.
2. Build with `./installer/build-installer.ps1 -IncludeVCRedist`.

The binaries are **not** committed to the repository (`.gitignore` excludes `*.exe` here). Check the
Microsoft Visual C++ redistributable license terms before distributing them.
