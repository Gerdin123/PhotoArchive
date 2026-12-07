# Clean Windows verification kit

This is a disposable release test, not the normal PhotoArchive installation. Use a fresh Windows x64 VM or a separate test account/computer without the .NET SDK, Rust, ExifTool or a previous PhotoArchive installation. The app itself needs no developer tools. The runner works with built-in **64-bit Windows PowerShell 5.1**; PowerShell 7 is also supported. No administrator access, Docker, extra SDK or test framework is required to run it.

## Prepare on the build machine

Build two increasing betas with the [installed-update harness](installer-updates.md). Run `./scripts/prepare-clean-windows-kit.ps1 -BeforeInstallerPath <harness-output>/beta-before/setup -AfterInstallerPath <harness-output>/beta-after/setup`. It verifies both installer/feed inventories, requires increasing versions on the same channel, and creates a new directory under `artifacts/releases/clean-windows-kit-*`.

Add `-CreateZip` to produce a sibling ZIP for transfer to another computer; its SHA-256 is printed with the output path. Extract the whole ZIP before running the script. Existing output folders/ZIPs are refused.

The kit contains the two setup files, the later full update package/feed, synthetic HEIF/MP4/AVI fixtures, this README, a PowerShell runner and `kit-manifest.json` with hashes. It contains no archive originals, developer SDK or repository checkout. Test candidates may be dirty/unsigned and unqualified for redistribution; this kit is not a public release. Keep its manifest together with results.

## Run on clean Windows

Copy the whole kit to a local writable directory. Open ordinary 64-bit Windows PowerShell in that directory and run `./verify-clean-windows.ps1`. Review downloaded scripts and their known hashes before unblocking a downloaded copy if Windows execution policy requires it. Do not disable system policy globally.

The runner refuses existing PhotoArchive installation/shortcuts and detected developer tools. It validates kit hashes, uses only a System32 PATH and an unrelated working directory, installs under a unique `runs/test-*/program` directory, and creates separate disposable data. It verifies:

- C# CLI preprocessing/SQLite, an intentionally corrupt update package, active-work defer and cached-startup defer, update/restart identity, and fixture SHA-256 retention.
- Packaged C# in-process preprocessing, thumbnails, explicit sidecar/embedded metadata export and verified original/backup/audit checks; HEIF through Rust and MP4/AVI native decoding/audio tracks.
- First-install GUI launch for icon/About and English/Swedish checks, then another launch after updating to check retained preferences, new version, image zoom, video/audio and offline operation. Close PhotoArchive and enter `PASS` at each prompt only if the checks passed.
- Uninstall, reinstall of the later version, final uninstall, removed shortcuts/registration, and retained fixture files. After manual review, actual application settings are also hashed across uninstall/reinstall; originals are checked separately before accepting intentional database edits.

Logs, result JSON and generated fixture data remain under `runs/test-*` for inspection. Cleanup only uninstalls the installation owned by that run and validates its registration path before invoking the uninstaller. Failed fixtures/evidence remain for diagnosis. Return `result.json`, logs and the original kit manifest; curate relevant evidence under `reports/verification/history/` before removing generated test data.

`-SkipManualChecks` leaves both manual GUI confirmations false. `-AllowDeveloperMachine` labels a build-machine rehearsal and never certifies a clean environment. A tool-detection check is supporting evidence, not proof of a pristine image: record the VM/image/account provenance as well. Cancellation/network failure, forced process interruption, real GitHub delivery and database migration recovery still need the remaining release matrix; a successful automated kit run does not imply these passed.

## Current environment and remaining matrix

The build host was identified on 2026-12-07 as Windows 11 Home, build 26200, with no Windows Sandbox executable. No Windows feature or VM was installed/enabled. A [Windows Sandbox-capable environment](https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/windows-sandbox-install) or another Windows x64 machine/VM is needed for independent certification.

Retain source commits and artifact hashes for every test. In addition to this kit, certify interrupted download/apply/restart recovery on a disposable VM snapshot, old-schema database backup/recovery and incompatible binary handling, offline GUI editing, and downloaded public beta-to-beta delivery after publication. Never force-kill a real user's archive workflow or claim the existing unit/build-machine tests are new clean-machine evidence.
