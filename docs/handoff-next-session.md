# Current checkpoint

Updated: 2026-12-07. Replace obsolete state; use Git history and reports for earlier checkpoints.

## Current work

The prior fifteen approved product tasks and workflow/cleanup work are complete. Windows release tasks REL-01 through REL-04 are implemented and verified. Follow the ordered [release plan](release-plan.md); REL-05 installer/updater integration is next. Use one agent and commit each completed task after its checks pass.

Committed milestones: REL-01 `31db20ea510a5b8bfe09021bf40a1113482ab25b`, REL-02 `c7413ff6af40f16c03fbdf6f4fb3a8c7b836080d`, REL-03 `4bf63ca881fda868cca88c80f16779a3aff4f567`. REL-04 validation uses that REL-03 commit plus relevant worktree changes. The implementation is committed after validation; artifact manifests identify the tested base/dirty state rather than claiming an official release.

Confirmed choices: public GitHub downloads, publisher `PhotoArchive`, unsigned first beta, self-contained Windows x64, version `1.0.0-beta.1`, pinned Velopack CLI 1.2.161. Publication is a separate explicit release action. The public release repository/feed still needs selection in REL-06.

## Implemented release contracts

- [Production builds](production-release.md): pinned SDK/tooling, guarded output paths, source/artifact hashes and release identity, all three engines, bundled ExifTool 13.66 (official ZIP supplied by the user; pinned SHA-256 verified), native media and explicit metadata export checks.
- [Product identity](product-identity.md): original SVG/PNG/nine-size ICO, GUI executable, localized About preserving open edits, explicit redirected helper/diagnostic protocols. Installer/shortcut/uninstall identity awaits REL-05.
- [Installation/data safety](installation-and-data.md): stable `PhotoArchive.Desktop` program ID separate from existing `PhotoArchive` data paths, installation/junction/ambiguous-path guards, payload user-data refusal, and one production schema-upgrade service. Existing versioned databases get verified online snapshots and permanent upgrade records/audits; incompatible or unresolved upgrades are refused. Recovery copies a verified snapshot to a new path; no automatic database downgrade/overwrite.

## Latest verification

REL-04 was verified on 2026-12-07 against base `4bf63ca881fda868cca88c80f16779a3aff4f567` with relevant uncommitted changes. Coverage comprises 562 unique .NET tests across projects: 94 App, 90 Core, 69 GUI, and 309 integration cases. The full integration rerun passed 302; seven later backup/path edge cases and all affected upgrade/boundary/import tests passed in the final 58-test selection. App localization was rerun (27 tests). Unchanged Core/GUI and remaining integration results were reused rather than rerunning media suites for new isolated edge cases.

The initial importer retry assertion was updated to retain its three preprocessing audits plus a separate completed initialization audit; no importer idempotence assertion was weakened. WAL snapshot content, backup integrity/hash, old-schema dates/tags/corrections/audits, future/gapped schema refusal before preprocessing, occupied paths, Windows junctions/aliases, disk space, locks, failures/interruption, competing schema changes, and recovery-to-copy checks passed. Release guards and the final self-contained package's Rust/C# workflows, HEIF/native decoding, SQLite, MP4/AVI playback and metadata-export checks passed. See [REL-04 evidence](../reports/verification/history/2026-12-07/rel-04/summary.json).

Earlier [REL-01](../reports/verification/history/2026-12-07/rel-01/summary.json), [REL-02](../reports/verification/history/2026-12-07/rel-02/summary.json), and [REL-03](../reports/verification/history/2026-12-07/rel-03/summary.json) evidence remains historical. Rust source/dependencies are unchanged since the verified 18-test Windows-target/lint pass. No installer/update/uninstall or clean-machine certification is implied; those remain REL-05/REL-08. Nothing has been signed, uploaded, or publicly released.
