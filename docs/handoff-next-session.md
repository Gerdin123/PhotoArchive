# Current checkpoint

Updated: 2026-12-07. Replace obsolete state; use Git history and reports for earlier checkpoints.

## Current work

The prior fifteen approved product tasks and workflow/cleanup work are complete. Windows release tasks REL-01 through REL-05 are implemented and verified. Follow the ordered [release plan](release-plan.md); REL-06 local distribution preparation is implemented; its live network acceptance awaits authorized public releases. REL-07 notice collection is implemented; native redistribution review remains open. Continue clean Windows readiness and resolve the native source mapping before publication. Use one agent and commit each completed task after its checks pass.

Committed milestones: REL-01 `31db20ea510a5b8bfe09021bf40a1113482ab25b`, REL-02 `c7413ff6af40f16c03fbdf6f4fb3a8c7b836080d`, REL-03 `4bf63ca881fda868cca88c80f16779a3aff4f567`, REL-04 `429214c4418c202b4eba2bbaf3d95b60a2f0e894`. REL-05 validation uses that REL-04 commit plus relevant worktree changes. Its implementation is committed after validation; artifact manifests identify the tested base/dirty state rather than claiming an official release.

Confirmed choices: public GitHub downloads, publisher `PhotoArchive`, unsigned first beta, self-contained Windows x64, version `1.0.0-beta.1`, pinned Velopack SDK/CLI 1.2.161. The existing public `Gerdin123/PhotoArchive` repository is the configured download source. Publication is a separate explicit release action. Nothing has been signed, uploaded, pushed, or publicly released by this work. [Distribution commands](distribution.md) prepare hashes/notes locally and create a draft only when explicitly invoked. Current public release count is zero; local GitHub CLI is not authenticated.

## Implemented release contracts

- [Production builds](production-release.md): pinned SDK/tooling, guarded output paths, source/artifact hashes and release identity, all three engines, bundled ExifTool 13.66 (official ZIP supplied by the user; pinned SHA-256 verified), native media and explicit metadata export checks.
- [Product identity](product-identity.md): original SVG/PNG/nine-size ICO, GUI executable, localized About preserving open edits, explicit redirected helper/diagnostic protocols.
- [Installation/data safety](installation-and-data.md): stable program identity separate from existing data paths, program-directory guards, payload user-data refusal, verified SQLite snapshots, permanent upgrade records/audits, schema compatibility and recovery-to-copy guards.
- [Installer/updates](installer-updates.md): per-user setup, shortcuts/uninstall, early lifecycle bootstrap, disabled automatic startup application, explicit localized check/download/confirm/restart, shared C#/Rust work leases, and static Rust CRT. Reusable installed-update verification refuses existing installations and uses disposable fixture data.

## Latest verification

REL-05 was verified on 2026-12-07 against base `429214c4418c202b4eba2bbaf3d95b60a2f0e894` with relevant uncommitted changes. Full solution build: zero compiler warnings/errors. Full .NET suite: 591 passed (107 App, 90 Core, 76 GUI, 318 integration), no failures/skips. Rust fmt/clippy and all 18 tests passed; the release-build command succeeded after restoring version sources, but a later package check found a stale shared beta.2 binary. See the corrected roundtrip below. NuGet reported no known vulnerable packages across all eight projects. Cargo dependencies are unchanged from prior same-day clean advisory checks. Release guards passed; six EN/SV update screenshots were reviewed and compared.

A real disposable per-user beta.1 installation updated to beta.2 and restarted with matching SDK/assembly identity. Shared work deferred both downloaded and cached-startup installation. Installed shortcuts/registration and full native/package workflows passed. Original, settings, archive, manifests/audits and SQLite fixture hashes remained unchanged through update and uninstall; registration/shortcuts were removed. The first run exposed a harness report-file sharing race after successful restart; a bounded retry fixed it, and the complete rerun passed using the same hashed packages.

See [REL-05 evidence](../reports/verification/history/2026-12-07/rel-05/summary.json), including both installer inventories and installed-data hashes. Test binaries remain in `artifacts/releases/installed-update-e30dd288e45d4cf78fd2e9ee6875564c`; successful verification scratch was removed. These are dirty-source candidates, not official release artifacts. Expected unsigned-packaging warnings remain by the user's beta choice. Clean Windows, real GitHub feed discovery, forced interruption and public delivery remain later release gates.

Earlier [REL-01](../reports/verification/history/2026-12-07/rel-01/summary.json), [REL-02](../reports/verification/history/2026-12-07/rel-02/summary.json), [REL-03](../reports/verification/history/2026-12-07/rel-03/summary.json), and [REL-04](../reports/verification/history/2026-12-07/rel-04/summary.json) evidence remains historical.

REL-06 local [preparation evidence](../reports/verification/history/2026-12-07/rel-06/summary.json) uses base `afb88f24a2d9bc9ce49de0959732838f9ea89ca0` plus relevant changes. Beta/stable, dirty-source refusal, hash/feed corruption, safe path and overwrite checks passed; a real REL-05 installer was prepared as test-only and cannot be uploaded by the draft script. Official release assets still require clean committed builds after redistribution/clean Windows gates.

## Packaging and legal-material follow-up

Root-package rebuild correction committed as `27f7b6d`: a return from beta.2 to beta.1 could reuse a stale Rust executable despite a successful Cargo build. Production now cleans only root-package Release artifacts, retaining dependency caches. Fresh beta.1 and beta.2 packages, actual installed update/defer/restart/uninstall and a subsequent beta.1 publish/setup all passed. [Correction evidence](../reports/verification/history/2026-12-07/rel-05-version-rebuild/summary.json) supersedes the earlier inference about the shared developer output; the earlier tested installer identities remain valid.

[Redistribution readiness](redistribution.md) and [evidence](../reports/verification/history/2026-12-07/rel-07/summary.json) record 45 NuGet/62 Cargo entries, exact upstream license pins, copied notices and signatures. License/distribution/release guards and all copied hashes passed. Final notice-bearing candidate: `artifacts/releases/rel-07-notices-final/{win-x64,setup}`. It is unsigned and dirty-source test-only. Native LibVLC/contribution source mapping, updater transitive notices and codec/static-runtime review remain unresolved. `RedistributionReviewComplete=false` blocks official distribution preparation. The LibVLC packaging site returned anti-bot HTML to raw/API reads; do not treat HTTP 200 as successful documentation retrieval.
