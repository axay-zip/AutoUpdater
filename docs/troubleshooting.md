# Troubleshooting

Logs: **Activity & Logs → Open log folder** (`%LocalAppData%\AutoUpdater\logs`). Elevated actions log to
`%ProgramData%\AutoUpdater\logs`. Sensitive data is redacted. Use **Copy diagnostics** in the remediation drawer
when reporting an issue.

| Symptom | Likely cause | What to do |
|---|---|---|
| "Microsoft Store or App Installer (winget) is missing" | App Installer not installed/outdated, or Store removed by policy | Install/update **App Installer** from Microsoft Store; on managed PCs ask IT |
| No winget results, scan is fast | winget source agreements not accepted / source broken | Run `winget source update` in a terminal; if it fails, `winget source reset --force` (admin) |
| App update fails: "is running — files are locked" | App (or tray process) open | Close it fully (Task Manager → Details), then Retry |
| "Downloaded installer does not match the expected checksum" | Publisher changed the installer; manifest not updated yet | Wait and retry later, or download from the official page and verify the signature. Never bypass the hash check |
| "A proxy, firewall or TLS inspection blocked the download" | Corporate proxy, antivirus HTTPS scanning, wrong clock | Fix date/time, configure proxy in Settings, allow the host in antivirus |
| "This installer needs you to click through it" | No silent installer | Use **Retry with installer window** |
| "No automatic update source for this app" | Registry/portable app without a package manager | Follow the manual steps (official site, verify signature) |
| UAC prompt never appears | Prompt hidden behind other windows | Look for the flashing shield in the taskbar |
| "Administrator permission was declined" | UAC cancelled | Retry and choose **Yes**, or ask an administrator |
| Driver search shows a Windows Update message | Windows Update service stopped/disabled or offline | Open Settings → Windows Update → Check for updates |
| Driver install blocked: "Connect AC power" | Laptop/handheld on battery or below minimum charge | Plug in AC; adjust the minimum in Settings |
| Driver update needs license terms | Update requires accepting a EULA | Install it from Settings → Windows Update → Optional updates |
| Restore point not created | System Restore off, or one was created < 24 h ago | Enable System Protection for C:, or continue without |
| Drivers page lists hardware you no longer have (e.g. an old graphics card) | Windows Update is offering a driver for a hardware ID that no connected device or installed driver matches, or a driver is still installed for a disconnected device | The row says "Device not found on this PC" / "Device not connected" and is never selected. Check **Details & data source** in the drawer; remove old devices via Device Manager → View → Show hidden devices |
| "Restart required" | Windows Update or the servicing stack flagged a pending restart (same signal as Settings › Windows Update) | Restart Windows |
| An app shows "Queued" after clicking Update | Another update is still running; installers run one at a time | Wait: queued updates start automatically. Press Cancel to stop the running update and clear the queue |
| Security check takes minutes the first time | NVD rate limit without an API key (~5 lookups / 30 s) | Wait, or set `AUTOUPDATER_NVD_API_KEY`; results are cached 24 h |
| Security finding says "Possible match" | Name-only match, or NVD lists all versions / uses a different version scheme | Open the CVE links and compare with the vendor advisory; ignore if your version is not affected |
| "Known vulnerable driver" | A driver file matches the LOLDrivers list by SHA-256 | Update/uninstall the software that installed it; turn on the vulnerable driver blocklist and Memory integrity |
| Security data sources show "Offline" | No internet; the last downloaded copy is used | Reconnect and press Check now |
| Wrong device profile | Unusual SMBIOS data | Use the profile chip on the dashboard or Settings → Diagnostic override; please report the model |
| Dashboard shows yesterday's apps immediately | The last finished scan is kept in `%LocalAppData%\AutoUpdater\scan-cache.json` | Wait for the stage cards to leave "Saved scan", or press Scan now. Delete the file to start blank |
| "Set a GitHub repository (owner/name)" | Self-upgrade is off until Settings › AutoUpdater updates has `owner/name` | Enter the repository that publishes GitHub Releases, then Check for updates. `AUTOUPDATER_UPDATE_REPOSITORY` overrides the saved value |
| Update check says no installer for this PC | The latest release has no `AutoUpdater-Setup-<version>-x64.exe` (or arm64) plus `SHA256SUMS.txt` | Publish both files on the release. Pre-release tags (`v1.2.0-beta`) are skipped |
| "does not match SHA256SUMS.txt" | The download changed in transit or the checksum file lists a different build | Do not run the file. It is deleted. Download the release again from GitHub |
| Battery health "Unavailable" | Firmware/driver does not expose design capacity to standard users | Expected on some devices |
| BIOS status "Verify on the vendor portal" | No reference data for this model | Use the support portal link; optionally maintain a catalog (see `docs/samples`) |
| App does not start on Windows 10 | OS older than 1809 or missing updates | Update Windows; check the log folder for errors |

## Resetting

Delete `%LocalAppData%\AutoUpdater\settings.json` to restore default settings (exclusions and pins are lost).
