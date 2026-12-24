# Security policy

## Supported versions

Security fixes are shipped in the latest GitHub release of LaptopedWM. Older builds are not
patched separately — use the in-app updater or download the newest release.

## Reporting a vulnerability

Do **not** open a public issue for a security problem.

- Preferred: open a private report through GitHub Security Advisories:
  https://github.com/snassyyyVLR/LaptopedWM/security/advisories/new
- If GitHub private reporting is unavailable, email **ultracatforpro@gmail.com** with
  `LaptopedWM security` in the subject.

Please include:

- LaptopedWM version (File properties or tray → Check for updates) and Windows build;
- the affected component (overlay, capture, updater, installer, touchpad takeover, stores);
- steps to reproduce, expected impact, and any proof-of-concept;
- relevant log excerpt or `%APPDATA%\LaptopedWM\LaptopedWM.log` if it helps. The log can contain
  window titles and application names, so trim or redact anything private before sending.

You can expect an acknowledgement within a few days, a triage/severity reply, and credit in the
release notes if you want it.

## In scope

- The LaptopedWM application, its Windows Graphics Capture usage, global hooks and touchpad
  takeover code.
- The in-app updater and installer: downloaded binary handling, SHA-256 verification, helper
  process arguments, rollback and startup checks.
- Release artifacts published under
  https://github.com/snassyyyVLR/LaptopedWM/releases.

## Out of scope

- Vulnerabilities in third-party dependencies or Windows itself (report those upstream).
- SmartScreen warnings or reputation issues: release builds are currently unsigned because no
  trusted Authenticode certificate is configured. Verify downloads against `SHA256SUMS.txt`.
- Attacks that already require administrator rights, physical access, or a compromised local
  account.

## Update safety notes

The in-app updater reads release metadata from GitHub, downloads `LaptopedWM.exe` and
`SHA256SUMS.txt` over HTTPS, verifies the SHA-256 of the downloaded executable, and only then
runs the helper that replaces the running binary. If the new build does not start, the helper
restores the previous executable automatically. Release assets are unsigned; the published
`SHA256SUMS.txt` is the integrity reference.
