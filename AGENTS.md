# AGENTS.md - PhotoArchive

## Purpose and working style

PhotoArchive is a local-first photo archive: deterministic preprocessing followed by manual review. Data safety, traceability, and repeatability take priority over speed.

- Use one agent. Do not spawn subagents or parallel agent work unless the user explicitly requests it for the current task. Time savings alone do not justify delegation.
- Keep changes within the requested scope. Investigate, implement, verify, and review sequentially; do not create a standing planner/reviewer/tester team.
- Start from the task's acceptance criteria. For a small fix, use a short plan; for a cross-layer change, record the contracts and failure cases before editing.
- Read only relevant guidance and source sections. Search paths/symbols first; avoid loading every document, whole source trees, or historical logs. Do not reread instructions already supplied in the chat unless checking the current file for an edit.
- Keep useful command output in ignored `reports/verification/runs/` logs. Report outcomes and actionable failures rather than complete successful logs. Use `obj/` for disposable scratch work, remove it when finished, and never make source/build inputs depend on scratch files. Preserve reusable evidence under `reports/` as described in its README.
- At handoff, state what changed, why, verification performed, and material limitations. Do not claim checks that were not run.

## Safety invariants

- Preserve originals by default. Prefer copy, verify SHA-256, then optionally remove a source only through an explicitly authorized workflow. Test file/metadata mutations on disposable fixture copies.
- App file mutations must produce an `OperationLog` entry and be reversible or traceable through a permanent manifest/audit. Date metadata changes must also create `ManualCorrection` records.
- Plan and validate preprocessing before execution; the start or rebuild action authorizes interactive preprocessing. Revalidate any explicitly supplied approved plan. Write the manifest before execution and retain final results/errors permanently.
- Reject unsafe input/output overlap, check disk space, detect collisions before writing, and never silently overwrite. Resolve permitted collisions deterministically and record the decision.
- Exact duplicates use SHA-256 content hashes. Similarity is a manual review aid and must never cause automatic deletion.
- Treat EXIF/XMP dates as evidence. Preserve uncertainty and confidence; filesystem/import dates are not high-confidence capture dates.
- Preserve unsupported files and their names. Keep duplicate-to-canonical links. Strict calendar decades only, e.g. `2000-2009`.
- Manual corrections update SQLite first. Metadata write-back is a separate explicit action, sidecar-first; embedded writes require the managed-copy confirmation, backup, and recovery safeguards.
- Soft deletion hides database records and moves only safe managed copies into `Deleted/` beside the database. Preserve original-only files; audit delete/restore and collision decisions.
- If safety is uncertain, preserve the file and mark it `NeedsReview`.

## Architecture and UI boundaries

- C#/.NET 10, Avalonia, EF Core/SQLite, Rust preprocessing, ExifTool, and structured Serilog logging are the established stack.
- Keep domain rules in `PhotoArchive.Core`; filesystem, SQLite, ExifTool, and decoding adapters in `PhotoArchive.Infrastructure`. Use small services with explicit interfaces; keep metadata extraction, date inference, hashing/duplicate selection, planning, and execution separate.
- External preprocessors own preprocessing and durable manifest output. The app validates/imports manifests transactionally; retain in-process C# alongside the queued Rust engine. Preserve schema compatibility and C#/Rust parity.
- Use EF Core migrations for schema changes and keep mappings explicit. Preserve provenance, manual corrections, and audit history on re-import.
- Define Avalonia visual trees in `.axaml`, with state/actions in viewmodels/application services. Code-behind is limited to platform/view adapters. Views must remain replaceable.
- Translate `/design` mockups into native XAML; no runtime HTML or WebView unless explicitly requested. Use shared styles and reusable controls; no runtime sample data.
- Visible UI strings come from the language store. Preserve English/Swedish runtime switching, fallback, and open archive/unsaved-edit state.
- Keep media decoding bounded and isolated. Bulk video thumbnails use deterministic generated posters without native decoding. Interactive video stays in-app without native child-window hosts or visible helper windows.

## Read by task

Read the relevant rows, not the entire table's documents. These linked contracts remain requirements; moving them out of this file does not weaken them.

| Work | Read |
| --- | --- |
| Layer/service boundaries, entities | [Architecture](docs/architecture.md) |
| Naming, duplicates, collisions, manifest/import | [Archive rules](docs/archive-rules.md) |
| Date inference or metadata writes | [Metadata policy](docs/metadata-policy.md) |
| Rust runner, decoding bridge, Windows packaging | [Rust preprocessing](docs/rust-preprocessing.md) |
| Versioned production folder or release artifact | [Production build](docs/production-release.md) |
| Avalonia layout, review behavior, playback | [UI guidelines](docs/ui-guidelines.md) |
| Localization or settings persistence | [Localization](docs/localization.md), [settings recovery](docs/settings-recovery.md) |
| Delete/restore, tags, date filtering | [Lifecycle](docs/delete-and-restore.md), [tags](docs/tag-management.md), [date ranges](docs/home-date-ranges.md) as applicable |
| Home queries, sorting, paging | [Home performance](docs/home-performance.md) |
| Verification or screenshot baselines | [Verification](docs/verification.md), [GUI checks](docs/gui-regression-tests.md) when relevant |
| Benchmark history or retained verification evidence | [Reports and retention](reports/README.md) |
| Why an approved behavior exists | [Approved decisions](docs/approved-decisions.md) |
| Next Windows installer, update, and 1.0 release work | [Release plan](docs/release-plan.md) |
| Resuming unfinished work | [Current checkpoint](docs/handoff-next-session.md) |

## Verification and maintenance

- Use the repository's `photoarchive-verify` skill for code verification or an explicit verification request. Run affected tests after code changes and fix failures before handing off.
- Changed naming, dates, duplicates, file movement, or metadata writes require expected, negative, and edge-case coverage; preserve golden/snapshot output plans.
- Fix compiler/analyzer warnings and known dependency vulnerabilities; do not suppress them by default. Any defensible exception must be narrow, documented, and covered. `Directory.Build.props` enforces warnings as errors.
- Run broader checks when shared contracts, dependencies, packaging, or cross-layer behavior warrant them. Reuse successful results until subsequent changes invalidate them. Documentation-only edits need link/consistency/skill checks, not the media suites.
- Keep durable rules here, detailed contracts in their owning documents, and dated progress in the checkpoint. Replace obsolete checkpoint text instead of appending contradictory history. Record verified commit/date and distinguish earlier evidence from new runs.
- Do not expand into cloud sync, face recognition, AI tagging, automatic similarity deletion, multi-user collaboration, or mobile work without an explicit scope change.
