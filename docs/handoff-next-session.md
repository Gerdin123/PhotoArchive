# Current checkpoint

Updated: 2026-12-07. Replace obsolete state; use Git history/reports for earlier checkpoints.

## Current work and next action

The prior product/workflow cleanup tasks and release tasks REL-01 through REL-05 are implemented. REL-06 distribution preparation, REL-07 legal-material collection and REL-08 portable test preparation are implemented, with their remaining acceptance gates explicitly open in the [release plan](release-plan.md). Use one agent and commit completed changes separately after checks pass.

The user has another Windows computer available. Transfer `artifacts/releases/PhotoArchive-Windows-Test-Kit.zip`, extract it to a writable local folder, then run `./verify-clean-windows.ps1` in ordinary 64-bit Windows PowerShell. Use a fresh test account/computer without developer tools or existing PhotoArchive installation/shortcuts. Follow both manual GUI prompts, then retain `runs/test-*/result.json` and logs. See [kit instructions](clean-windows-testing.md). The kit itself needs no SDK or PowerShell 7.

After receiving that evidence, complete clean-machine/forced-interruption and migration-recovery checks, resolve native redistribution source/notice mapping, then prepare clean committed official artifacts. Public beta delivery and a real GitHub beta-to-beta discovery/download remain explicit later actions; nothing has been signed, pushed, uploaded, tagged or published by this work. Local GitHub CLI is not authenticated. Do not mark the release complete from developer rehearsals.

## Decisions and committed milestones

Public GitHub downloads; publisher `PhotoArchive`; unsigned first beta; self-contained Windows x64; version `1.0.0-beta.1`; Velopack SDK/CLI 1.2.161; existing public `Gerdin123/PhotoArchive` repository. Program ID `PhotoArchive.Desktop` remains separate from unchanged `%LocalAppData%/PhotoArchive` data/settings paths. Archive/database locations stay user-selected.

REL-01 `31db20ea510a5b8bfe09021bf40a1113482ab25b`, REL-02 `c7413ff6af40f16c03fbdf6f4fb3a8c7b836080d`, REL-03 `4bf63ca881fda868cca88c80f16779a3aff4f567`, REL-04 `429214c4418c202b4eba2bbaf3d95b60a2f0e894`, REL-05 `afb88f24a2d9bc9ce49de0959732838f9ea89ca0`. Distribution preparation `b1d57b4`; Rust version-cache correction `27f7b6d`; legal-material collection `f24b55a`; SQLite fixture isolation `e5f3668`; Unicode fixes `378fc02a1c05b7f25bfab0ab7a46234e8ddef407`. Portable preparation is committed after the verification below. Artifact manifests identify tested source bases plus dirty changes; they are test candidates, not official release builds.

## Implemented contracts

- [Production](production-release.md), [identity](product-identity.md), [installation/data recovery](installation-and-data.md): bundled runtimes/engines/ExifTool, icon/About/GUI launch, original-safe manifests, guarded paths and verified SQLite backups/audits/compatibility/recovery-to-copy.
- [Installer/updates](installer-updates.md): per-user setup, shortcuts/uninstall, early bootstrap, user-confirmed EN/SV update flow, automatic startup application disabled, C#/Rust activity leases and static Rust CRT.
- [Distribution](distribution.md): hashed bundles, release notes, beta/stable channels and a clean-source draft-upload command; public-feed acceptance remains pending publication.
- [Redistribution](redistribution.md): 45 NuGet/62 Cargo entries, pinned upstream legal texts and copied notices. Native LibVLC/contribution source mapping, updater transitive notices and codec/static-runtime review remain open; `RedistributionReviewComplete=false` blocks official distribution preparation.
- [Unicode compatibility](exiftool-windows-compatibility.md): ExifTool/Perl UTF-8 process manifests preserve code/settings and include modification provenance/sources. Worker JSON explicitly uses UTF-8 for raw Rust paths; binary frames are unchanged.

## Latest verification

592 unique .NET cases passed: 107 App, 90 Core, 76 GUI and 319 integration. Full build had zero warnings/errors. An initial parallel integration run hit a disposed SQLite handle while other fixture cleanup cleared global pools. Integration classes now run sequentially; all 319 passed, retaining explicit concurrency tests and all assertions. App/Core/GUI results from that same source remain valid. Rust source/dependencies are unchanged since the prior 18-test fmt/clippy pass. Same-day NuGet checks reported no known vulnerabilities; Cargo advisory evidence remains unchanged.

Fresh beta.1 and beta.2 publishes, installed update/defer/restart and uninstall passed. A complete PowerShell 5.1 rehearsal from a Japanese installation/output path additionally passed corrupt-download rejection, native HEIF/MP4/AVI, metadata export and original/backup/audit checks, fixture hashes, reinstall and uninstall. Both manual GUI confirmations and clean-environment claims remain false in that rehearsal. Final restored beta.1 publish/setup also passed; candidate: `artifacts/releases/rel-08-unicode-final/{win-x64,setup}`. The transferred runner is byte-identical to the rehearsed runner; every ZIP entry/hash was verified. Prior disposable kit folders were removed after curating evidence.

The first adjacent-beta fixture exposed stale shared Rust output after returning to an older Cargo version; production now rebuilds only root-package Release artifacts before version smoke checks. Unicode rehearsal exposed vendor launcher/Perl code-page failure and raw UTF-8 worker input corruption; both are fixed and covered. The kit also explicitly reads Rust JSON as UTF-8 under Windows PowerShell 5.1. Expected unsigned-packaging warnings remain by the user's beta choice.

Evidence: [REL-05](../reports/verification/history/2026-12-07/rel-05/summary.json), [Rust version correction](../reports/verification/history/2026-12-07/rel-05-version-rebuild/summary.json), [distribution preparation](../reports/verification/history/2026-12-07/rel-06/summary.json), [legal materials](../reports/verification/history/2026-12-07/rel-07/summary.json), [SQLite test isolation](../reports/verification/history/2026-12-07/sqlite-fixture-isolation/summary.json), [Unicode correction](../reports/verification/history/2026-12-07/unicode-installation/summary.json), and [portable preparation](../reports/verification/history/2026-12-07/rel-08-prepared/summary.json). Earlier REL-01 through REL-04 reports remain historical.
