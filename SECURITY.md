# Security policy

AutoUpdater installs software and drivers, so security reports are welcome.

* Please report vulnerabilities **privately** through GitHub's "Report a vulnerability" (Security Advisories)
  on this repository instead of opening a public issue.
* Include the version, Windows build, steps to reproduce and (redacted) logs from `%LocalAppData%\AutoUpdater\logs`.

Design guarantees you can rely on (and that a report should challenge):

* The UI runs as the standard user; privileged work runs only through the allow-listed elevated worker
  (`CreateRestorePoint`, `InstallDriverUpdates`, `ChocolateyUpgrade`) with validated arguments.
* External tools are started without a shell, with argument lists, and package ids are validated.
* AutoUpdater upgrades itself only from a GitHub repository the user named (`owner/name`). The installer URL must
  stay on that repository's `https://github.com/.../releases/download/` path, and the file must match `SHA256SUMS.txt`
  before it is launched. Pre-release tags are ignored.
* Installer hash checks are never bypassed; BIOS/UEFI firmware is never written by the app.
* Logs and copied diagnostics are redacted (user paths, names, e-mail addresses, tokens).
