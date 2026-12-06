# Approved product decisions

These decisions were approved on 2026-11-11 and carried through the completed Windows implementation recorded in the [checkpoint](handoff-next-session.md). They preserve the durable requirements from the former local, ignored implementation plan. This document explains the decisions; it is not an active task queue or permission to rerun destructive workflows.

| Area | Approved behavior and owning contract |
| --- | --- |
| Manifest handoff | External C# and Rust produce a versioned manifest; the app validates/enriches legacy facts and imports transactionally. Copy/import failures retain evidence without partially updating review state. [Archive rules](archive-rules.md) |
| Rust preprocessing | Package Windows first, retain both C# alternatives, prefer available Rust on a new Windows setup, and require preview approval/revalidation for every engine. Rust owns thumbnails/posters and manifest results; compare shared fixtures. [Rust contract](rust-preprocessing.md) |
| CLI validation | Retain positional/named paths, reject ambiguous mixtures, missing values and unknown/conflicting arguments before writes; `--db` requires `--execute` or `--write-metadata`. [CLI entry point](../src/PhotoArchive.Cli/Program.cs) |
| External process lifecycle | Setup supports Cancel and a configurable 30-minute default timeout, process-tree cleanup, bounded diagnostics, concurrent stdout/stderr draining, and cancellation before import. [Rust/process contract](rust-preprocessing.md) |
| Full-resolution inspection | Inline pan/zoom, fit and 1:1, correct orientation, bounded memory, isolated decoding, every supported format including TIFF/HEIC/HEIF, and cancellation/corrupt-media handling. [UI contract](ui-guidelines.md) |
| Language | English/Swedish runtime switching from setup/settings; saved preference beats system language, English is fallback, and archive/unsaved state survives. [Localization](localization.md) |
| Edit redesign | Native Avalonia translation of the Edit mockup, responsive layout, existing review/video/inspection behavior, and parity across narrow/wide views. [UI contract](ui-guidelines.md) |
| Video failures | Poster plus inline error and retry; test codecs, corruption, seek/replay, stale events, and disposal, including real Windows MP4/AVI audio/video. [UI contract](ui-guidelines.md) |
| Settings recovery | Atomic flushed writes, last-valid backup, backup/default recovery without overwriting corrupt evidence on load, localized notice and log details. [Settings](settings-recovery.md) |
| GUI regression | Windows keyboard interactions and inspected screenshot baselines for setup/approval/progress, Home, responsive Edit, and video states. [GUI checks](gui-regression-tests.md) |
| Metadata export | Sidecar-first, with separately confirmed embedding only into managed JPEG copies; verified backup, atomic publication, audit, and recovery preserve originals. [Metadata policy](metadata-policy.md) |
| Archive tags | Edit opens rename/retype/merge/delete management; confirm cross-type merges and preserve destination type, deduplicate links, audit transactionally, refresh filters, preserve unsaved fields. [Tags](tag-management.md) |
| Date ranges | Inclusive local-calendar dates intersect year/decade filters; retain year precedence and prior results after invalid input. [Date ranges](home-date-ranges.md) |
| Delete/restore | Original-only records hide without moving originals. Audited managed transfers preserve prior paths/statuses, recover failures, and restore with safe collision handling. [Lifecycle](delete-and-restore.md) |
| Home performance | Target 250 ms p95 after opening 50,000 files for filter/sort/page; push work into SQLite when benchmarks require it and preserve order/count/page parity. [Benchmark](home-performance.md) |

Cloud sync, face recognition, AI auto-tagging, automatic deletion of similar media, multi-user collaboration, and mobile clients remain outside the approved scope.
