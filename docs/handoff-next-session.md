# Current checkpoint

Updated: 2026-12-06. Keep this file short and replace obsolete state; use Git history for prior checkpoints.

## Product baseline

The fifteen approved implementation tasks are recorded as complete on Windows. The maintained [approved decisions](approved-decisions.md) and task-specific contracts replace the old ignored implementation plan as the durable source of requirements.

Implemented areas include:

- Rust plus both C# engines, preview approval, versioned/legacy manifest import, strict CLI parsing, cancellation/timeouts, and force-clean rollback.
- Bounded full-resolution inspection with orientation, TIFF/HEIC/HEIF support, and Rust thumbnail decoding through the packaged helper.
- English/Swedish runtime switching, responsive native-XAML Edit, and settings backup/recovery.
- In-app MP4/AVI playback and failure/retry/replay/disposal coverage, plus inspected GUI baselines.
- Sidecar-first metadata export and separately confirmed managed-JPEG embedding with backup/recovery.
- Archive tag management, inclusive local-calendar Home ranges, original-safe delete/restore, and SQLite Home filtering/sorting/paging.
- Windows self-contained publishing and packaged Rust/C# smoke checks.

There is no unfinished task carried forward from that approved sequence. Follow the next user request; do not restart completed milestones from old backlog descriptions. Cross-platform release validation beyond the documented Windows work is not established by this checkpoint.

## Verification evidence

The previous checkpoint recorded 502 .NET tests and 15 Rust tests passing without warnings/skips, clean NuGet/OSV advisory checks on 2026-12-06, a Windows self-contained publish, and packaged Rust/C# smoke checks. These are historical results, not tests rerun for the workflow documentation change. That checkpoint did not record the exact tested commit or full commands; do not infer them.

Repository baseline inspected for the workflow update: `a63458d10c6487577d613372ca506051e1589bca` (2026-12-06). The initial working tree was clean. Verification commands and selection rules now live in [verification](verification.md).

Workflow and temporary-file cleanup verification on 2026-12-06, against the above base with relevant uncommitted changes: clean .NET/Rust rebuilds succeeded, the .NET build had zero warnings/errors, all 502 .NET tests were verified after rerunning affected metadata tests with the Windows-compatible C locale, and 15 Rust tests passed. The first .NET run had five locale-related metadata/GUI failures; the passing reruns and exact commands are recorded in [cleanup verification](../reports/verification/history/2026-12-06/temporary-cleanup/summary.json). The Home benchmark now writes outside build output and passed at approximately 109/52/129 ms p95 for filter/sort/page. Useful historical reports are preserved under [reports](../reports/README.md), while obsolete scratch/build outputs and the superseded temporary plan were removed. Build outputs regenerated for verification are disposable and must be rebuilt before the next code test run. The skill frontmatter was checked directly because the bundled validator lacks PyYAML.

## Agent workflow

Use one agent, relevant documents only, and the repository-local `photoarchive-verify` skill for code verification. No parallel delegation unless the user explicitly requests it for the current task. Keep scope and acceptance criteria in the task chat; create a durable handoff only when work spans sessions or remains incomplete.
