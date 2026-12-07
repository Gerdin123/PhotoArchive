# Current checkpoint

Updated: 2026-12-07. Replace obsolete state; use Git history and reports for earlier checkpoints.

## Product baseline

The fifteen prior approved implementation tasks are complete on Windows. The maintained [approved decisions](approved-decisions.md) and feature contracts describe that behavior. Workflow/cleanup work is committed through `df02aefe1eb6fe53851a422a02b6f838c6a065b3`.

## Release progress and next task

REL-01 is complete: pinned, guarded Windows x64 production publishing; release identity `1.0.0-beta.1`; self-contained .NET and retained Rust/C# engines; artifact hashes and version checks. Follow [production build](production-release.md).

REL-01 is committed as `31db20ea510a5b8bfe09021bf40a1113482ab25b`; its default publish from that clean commit passed. REL-02 is committed as `c7413ff6af40f16c03fbdf6f4fb3a8c7b836080d`: the user-supplied ExifTool 13.66 x64 ZIP matched its pin and enhanced package checks passed. REL-03 is complete: original icon, English/Swedish About, GUI launch and preserved redirected helper modes. REL-04 (installation/user-data boundaries and database upgrade safety) is next in the [release plan](release-plan.md). Installer/update integration, clean-machine certification, and publication remain pending.

Confirmed user choices: public GitHub downloads, publisher `PhotoArchive`, unsigned first beta. Publication remains a separate release action. Use one agent and commit each completed task after its checks pass.

## Latest verification

REL-03 on 2026-12-07 against base `c7413ff6af40f16c03fbdf6f4fb3a8c7b836080d` with relevant uncommitted changes: all 523 .NET tests passed, including About live localization/preserved edits and binary workers. The final title binding received an additional localized-XAML check and production build. Reviewed English/Swedish screenshots, deterministic nine-size icon regeneration, published PE GUI/icon/version resources, product/publisher checks, release guards, and complete packaged smoke passed. PowerShell diagnostics explicitly redirect/wait for GUI executables rather than relying on console-launch behavior. [REL-03 evidence](../reports/verification/history/2026-12-07/rel-03/summary.json) records the package and limitations; installer/shortcut/uninstall identity awaits REL-05.

REL-01 was verified on 2026-12-07 against base `df02aefe1eb6fe53851a422a02b6f838c6a065b3` with relevant uncommitted changes. All 507 .NET tests passed. A fresh advisory query surfaced two serde_json advisories; the minimum and lockfile were updated to 1.0.157. All 17 patched Rust tests, warning-as-error linting, two C#/Rust parity tests, and packaged smoke checks passed. NuGet and OSV checks were clean (68 locked Cargo/tool packages). The full .NET pass was reused for unchanged C# code; affected Rust/parity/package checks were repeated after the dependency patch.

The earlier 675-file REL-01 candidate passed version, HEIF decoder discovery, copy/hash, C# database-import, and payload-exclusion checks. Source state, exact checks, artifact inventory, hashes, and limitations are retained in [REL-01 evidence](../reports/verification/history/2026-12-07/rel-01/summary.json).

Use [verification guidance](verification.md) for subsequent checks. Disposable build outputs are not source dependencies and can be rebuilt; reusable evidence belongs under reports.

REL-02 final checks on 2026-12-07 passed against base `31db20ea510a5b8bfe09021bf40a1113482ab25b` with relevant uncommitted changes: all 517 .NET tests, the prepared 18 Windows-target Rust tests/lint (unchanged Rust inputs), synthetic ZIP guards, and the complete 1,188-file production candidate. System32-only PATH checks covered all three engines, HEIF/native decoding, SQLite, MP4/AVI playback/audio tracks, sidecar/embedded export, verified backups/audits, unchanged pixels and originals. Successful scratch runs are removed; failed candidates/logs retain diagnosis until cleanup. This is build-machine payload evidence, not clean-machine installation/update certification. See [final REL-02 evidence](../reports/verification/history/2026-12-07/rel-02/summary.json); earlier prepared results remain historical.
