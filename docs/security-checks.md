# Security checks: vulnerabilities & post-quantum readiness

The **Security** page (and two dashboard tiles) answers two questions:

1. Is any software, driver, Windows component or CPU setting on this PC **known to be vulnerable** — and is it being
   **exploited in the wild** or **running right now**?
2. How **ready is this PC for post-quantum cryptography (PQC)**?

All checks are **read-only**. Fixes go through the normal update flow (winget/Chocolatey/Scoop/Windows Update) or
numbered manual steps. The check runs in the background after every scan (Settings › Security check) or on demand.

Code: `src/App.Security` (no UI dependency), tests in `src/App.Tests/Security`.

## Data sources

| Source | What it provides | How it is used | License / terms |
|---|---|---|---|
| **CISA KEV** (Known Exploited Vulnerabilities) — `cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json` | ~1,800 CVEs confirmed exploited in the wild | Downloaded (cached 12 h), matched on this PC: flags "EXPLOITED", raises severity | CC0 1.0 |
| **NVD CVE API 2.0** — `services.nvd.nist.gov/rest/json/cves/2.0` | CVEs with affected version ranges per product (CPE) | `virtualMatchString=cpe:2.3:a:VENDOR:PRODUCT:VERSION` per mapped app (cached 24 h) | U.S. government data; attribution notice shown in the app (VERIFY wording) |
| **LOLDrivers** — `loldrivers.io/api/drivers.json` | Vulnerable/malicious Windows drivers by SHA-256 | Downloaded (cached 3 days); every installed kernel driver is hashed locally | Apache-2.0 (`licenses/LOLDrivers-LICENSE.txt`) |
| **Windows Update Agent** | Pending updates with Microsoft severity, CVE ids, KB numbers | Read locally, after the driver search finishes (same query as the System Info tile) | Part of Windows |
| **Windows kernel / WMI / registry** | Speculative-execution mitigations, driver blocklist, memory integrity | Read locally | Part of Windows |
| **Microsoft Lifecycle** dates | End of servicing per Windows build | Local table `Data/windows-lifecycle.json` (VERIFY dates) | Public documentation |

**Privacy:** the installed-app list is never uploaded. KEV and LOLDrivers are full downloads matched on the PC. NVD
lookups send only `vendor:product:version` (for example `7-zip:7-zip:24.07`) — they can be turned off in Settings.
Requests use a generic `AutoUpdater/<version>` user agent. An optional NVD API key is read from the
`AUTOUPDATER_NVD_API_KEY` environment variable only (never stored or logged).

## How apps are matched

1. `Data/cpe-map.json` maps ~45 popular apps to their NVD product id. Every id was verified against the NVD CPE
   dictionary; ids that did not resolve (Notepad++, OBS, KeePass, Slack, TightVNC, HandBrake…) were left out.
   `"exact": true` entries require the display name to *be* the product name ("Microsoft Edge" ≠ "Microsoft Edge
   For Game Bar").
2. For a mapped app, NVD is queried with the installed version. NVD evaluates its ranges; AutoUpdater then re-checks
   each CVE locally and keeps it only if this vendor/product is listed as **vulnerable** for this version (NVD also
   returns CVEs through unrelated configurations).
3. **Confidence**
   * **Confirmed** — an exact version or a version range includes the installed version.
   * **Possible** — NVD lists the product as affected for *all versions* (no range), or uses a different numbering
     scheme (dates vs. dotted versions), or the app is only name-matched against KEV. Possible findings are capped at
     Medium severity unless exploited, and the UI says the version could not be checked.
   * **Likely** — reported by Windows itself or matched by file hash.
4. Apps without a mapping are compared to KEV by **vendor + product name** with strict rules (vendor must appear in
   the publisher, product in the app name, generic product words such as "Windows" or "Server" are ignored,
   Microsoft products are left to Windows Update).
5. Findings are marked **RUNNING** when a running process lives in the app's install folder or reports the same
   product name.

## Windows, drivers, CPU

* **Pending security updates**: Microsoft severity (Critical/Important/…) and CVEs from Windows Update; exploited
  CVEs (KEV) raise the severity.
* **End of servicing**: only for builds in the local lifecycle table; unknown builds are never guessed.
* **Vulnerable driver blocklist** (`CI\Config\VulnerableDriverBlocklistEnable`) and **memory integrity** (HVCI,
  `Win32_DeviceGuard`).
* **LOLDrivers**: SHA-256 of each `Win32_SystemDriver` file; loaded vulnerable drivers rank High, malicious ones
  Critical.
* **CPU**: `NtQuerySystemInformation` speculation-control (Spectre v2) and KVA-shadow (Meltdown) flags — bit meanings
  follow Microsoft's published guidance (VERIFY when targeting new Windows versions).

## Post-quantum readiness

Score = (Ready × 1 + Partial × 0.5) / scored checks. *Informational* and *Not present* checks are not scored.

| Area | Check | Ready when |
|---|---|---|
| Operating system | Windows CNG provides **ML-KEM** / **ML-DSA** (`BCryptOpenAlgorithmProvider`) | Algorithm opens (direct probe, not a version guess) |
| Operating system | SLH-DSA | Informational (optional) |
| Network software | Chrome / Edge / Firefox hybrid ML-KEM TLS | Chrome/Edge 131+, Firefox 132+ (VERIFY) |
| Network software | Windows OpenSSH, Git for Windows SSH | 10.0+ ML-KEM default (9.x = Partial: sntrup761 hybrid) |
| Network software | OpenSSL copies bundled by apps (`libssl*/libcrypto*.dll`) | 3.5+; 1.x also flagged end-of-life |
| Developer runtimes | .NET | 10+ (MLKem / MLDsa APIs) |
| Developer runtimes | Java | 24+ (JEP 496/497) |
| Keys & certificates | Personal certificates (CurrentUser/LocalMachine My) | All ML-DSA = Ready; RSA/ECC = Partial; RSA < 2048 or SHA-1/MD5 = Not ready |
| Keys & certificates | Trusted roots | Informational counts (managed by Microsoft) |
| Hardware | TPM (TBS API) | Informational (current TPM 2.0 is RSA/ECC only — VERIFY) |

## Limits

* Coverage is limited to mapped apps + KEV + Windows Update + LOLDrivers; it is **not** a full vulnerability scanner
  or antivirus. Unmapped apps can still be vulnerable.
* NVD data quality varies (missing ranges, odd version schemes); such cases are shown as Possible, not hidden.
* Without an NVD API key, lookups are rate-limited (~5 per 30 s) — the first check can take a few minutes; results
  are cached for 24 hours in `%LocalAppData%\AutoUpdater\security`.
