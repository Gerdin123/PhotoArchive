# AGENTS.md — PhotoArchive

## Project goal
PhotoArchive is a local-first photo archive tool. It takes an unsorted, unorganized input folder and produces a clean, reviewable output archive. The first phase is deterministic preprocessing: detect exact duplicates, read metadata, infer capture dates, rename supported images, and organize files into a decade/year/day-friendly structure. The second phase is a manual review and correction UI for dates, duplicates, metadata, tags, and search/filtering.

The app must prioritize data safety, traceability, and repeatability over speed or clever automation.

## Core principles
1. Never destroy originals by default.
2. Every file operation must be reversible or traceable through a manifest/audit log.
3. Preprocessing must be deterministic: the same input and settings should produce the same plan.
4. Metadata extraction, date inference, duplicate detection, and file moving/renaming must be separate services.
5. The app must support a dry-run mode before changing files.
6. Manual corrections must be stored in the app database and optionally written back to EXIF/XMP only when explicitly requested.
7. Treat EXIF dates as evidence, not absolute truth. Some archives have damaged, missing, or overwritten metadata.
8. Use content hashes for exact duplicate detection, not filenames, file size alone, or timestamps alone.
9. Unsupported files should be preserved and organized, but not renamed.
10. Do not overwrite files silently. Resolve collisions explicitly and record the decision.

## Recommended stack
- Backend/runtime: C# on .NET 10 LTS.
- Preprocessing runtime: Rust CLI for deterministic high-volume preprocessing. The C# app should invoke this CLI, read its manifest output, and build/update the EF Core database from that manifest.
- UI: Avalonia UI for a cross-platform desktop app.
- Database: SQLite for local metadata, indexes, tags, corrections, and processing state.
- Data access: EF Core with SQLite. Use migrations for schema changes and keep entity mappings explicit and reviewable.
- Metadata: ExifTool as an external process for robust EXIF/IPTC/XMP read/write support. Wrap it behind an `IMetadataReader` / `IMetadataWriter` abstraction.
- Image decoding/thumbnails: ImageSharp, Magick.NET, SkiaSharp, or a video frame extraction service. Keep this behind an abstraction.
- Background jobs: .NET `BackgroundService`, channels, or TPL Dataflow for scanning/hash/thumbnail pipelines.
- Logging: Serilog structured logs.
- Tests: xUnit + Verify/snapshot tests for generated manifests and output paths.

## Suggested solution structure
```text
PhotoArchive/
  src/
    PhotoArchive.App/              # Avalonia desktop UI
    PhotoArchive.Core/             # Domain models and business rules
    PhotoArchive.Infrastructure/   # File system, ExifTool, SQLite, image libraries
    PhotoArchive.Cli/              # Optional CLI for preprocessing and tests
    PhotoArchive.Preprocessor/     # Rust CLI for deterministic preprocessing
  tests/
    PhotoArchive.Core.Tests/
    PhotoArchive.IntegrationTests/
  docs/
    architecture.md
    metadata-policy.md
```

## Domain model
Recommended core entities:

- `ArchiveFile`
  - `Id`
  - `OriginalPath`
  - `CurrentPath`
  - `OriginalFileName`
  - `Extension`
  - `FileSizeBytes`
  - `Sha256Hash`
  - `MediaKind` = `SupportedImage`, `SupportedVideo`, `Unsupported`, `Duplicate`, `Unknown`
  - `Status` = `Scanned`, `Planned`, `Processed`, `NeedsReview`, `Deleted`, `Duplicate`
  - `CreatedAtUtc`, `UpdatedAtUtc`

- `PhotoMetadata`
  - `ArchiveFileId`
  - `ExifDateTimeOriginal`
  - `ExifCreateDate`
  - `FileCreatedDate`
  - `FileModifiedDate`
  - `InferredTakenDate`
  - `DateConfidence` = `High`, `Medium`, `Low`, `Unknown`
  - `CameraMake`, `CameraModel`
  - `Width`, `Height`
  - `GpsLatitude`, `GpsLongitude`

- `DuplicateGroup`
  - `Id`
  - `Hash`
  - `CanonicalFileId`
  - `CreatedAtUtc`

- `Tag`
  - `Id`
  - `Name`
  - `Type` = `Person`, `Place`, `Event`, `Custom`

- `PhotoTag`
  - `ArchiveFileId`
  - `TagId`

- `ManualCorrection`
  - `ArchiveFileId`
  - `FieldName`
  - `OldValue`
  - `NewValue`
  - `Reason`
  - `CreatedAtUtc`

- `OperationLog`
  - `Id`
  - `OperationType`
  - `SourcePath`
  - `DestinationPath`
  - `Result`
  - `ErrorMessage`
  - `CreatedAtUtc`

## Preprocessing pipeline
Long-term direction: replace the C# preprocessing implementation with a standalone Rust CLI executable. The desktop app should start `Rust-preprocessor.exe`, pass the input path, output path, and options, then wait for Rust to complete all deterministic preprocessing work. Rust must write the permanent `manifest.json` and operation log. The C# layer then reads the manifest and builds or updates the EF Core SQLite database from it.

The Rust preprocessor must preserve the same safety rules, deterministic ordering, manifest schema guarantees, and dry-run behavior described in this document. The C# app must treat the manifest as the contract between preprocessing and review/database import.

The preprocessing phase should run in these steps:

1. Scan input folder recursively.
2. Classify files by extension and detected MIME/signature.
3. Compute SHA-256 hash for each file.
4. Group exact duplicates by hash.
5. Pick one canonical file per duplicate group.
6. Extract metadata for supported images.
7. Infer capture date using a clear priority order.
8. Generate an output plan without moving files yet.
9. Validate the plan for collisions and unsupported edge cases.
10. Execute the plan only after dry-run/preview approval.
11. Write a manifest and operation log.

## Date inference policy
Use this order when deciding the photo date:

1. `EXIF:DateTimeOriginal`
2. `EXIF:CreateDate`
3. `XMP:DateCreated`
4. Filename date patterns, if unambiguous
5. File system created/modified date
6. Unknown date bucket

Date confidence:

- `High`: EXIF/XMP capture date exists and is plausible.
- `Medium`: date was inferred from filename or nearby grouped photos.
- `Low`: date came only from file system timestamps.
- `Unknown`: no reliable date could be inferred.

Never silently treat CD burn/import timestamps as capture dates with high confidence.

## Output folder rules
Root output structure:

```text
Output/
  Photos/
    2000-2009/
      2007/
        20070414 - 1.jpg
        20070414 - 2.jpg
  Duplicates/
    2000-2009/
      2007/
        <original filename>
  Unsupported/
    TechnicalMetadata/
      2000-2009/
        2007/
          <original filename>
    2000-2009/
      2007/
        <original filename>
    UnknownDate/
      <original filename>
  Manifests/
    preprocessing-YYYYMMDD-HHMMSS.json
    operations-YYYYMMDD-HHMMSS.log
```

Decade folders must use strict calendar decades only. Examples: `1990-1999`, `2000-2009`, `2010-2019`, `2020-2029`. Do not use inclusive 11-year buckets such as `2000-2010`, `2011-2020`, or `2021-2030`.

Supported images are renamed as:

```text
yyyyMMdd - n.ext
```

Where `n` is the chronological order for that day. The earliest photo that day gets `1`. If timestamps are missing but dates match, use stable ordering by original path and hash.

Unsupported files are organized by inferred date when possible, but must keep their original filenames. Technical camera/index sidecar files with `.info`, `.pe3`, and `.pe4` extensions should be routed under `Unsupported/TechnicalMetadata/` before the date bucket so they are separated from more human-consumable unsupported documents and media.

Duplicates should not be renamed by default. Store them under `Duplicates` and keep a manifest link to their canonical file.

Soft-deleted images and videos should be marked `Deleted` in the database, hidden from the default UI, moved under a `Deleted/` folder beside the SQLite database, and recorded in `OperationLog`. Do not delete originals or silently overwrite existing deleted files; resolve deleted-folder collisions with a deterministic suffix. The cleaned output image/video folders should contain only files the user has kept plus other managed non-review artifacts such as duplicates, unsupported files, thumbnails, and manifests.

## Manual review UI requirements
The UI must keep display logic separate from application logic. Views should be replaceable without changing preprocessing, database import, review workflows, tagging, date correction, duplicate handling, or metadata write-back behavior. Put user actions and state transitions in viewmodels/controllers/application services, not directly in Avalonia controls, so a redesigned UI or a second UI can be developed alongside the current one and switched without affecting core logic.

The review UI should support:

- A directory setup view for choosing the original unprocessed folder, cleaned output folder, and local SQLite database. If the selected archive database is empty, the app should run deterministic preprocessing before opening review.
- A directory home view with a paged subset of images for the selected archive.
- Browse photos by date, decade, year, tag, duplicate group, and review status.
- Sort and filter from the home view by date, tags, review status, duplicate state, unprocessed state, and uncertain dates.
- Show metadata and date confidence clearly.
- View and edit supported video files, starting with `.mp4` and `.avi`, including in-app audio/video playback, generated thumbnails, a visible thumbnail/poster frame before playback, duration display, seek/scrub controls, replay after completion, video metadata display, tags, duplicate status, review status, and date correction where metadata permits. Clicking the video surface should toggle play/pause without visible transport buttons over the video, and after playback ends the next click should restart from the beginning. Do not delegate normal video playback to the OS default program, and do not create native child-window video hosts or visible helper windows for thumbnail extraction. Bulk preprocessing must not use native video decoding for thumbnails; use a stable generated poster so a malformed video cannot crash the whole preprocessing run.
- Show nearby photos by date/time.
- Show visually similar/related photos using one or more heuristics:
  - same day or nearby dates
  - same folder/source batch
  - average color / perceptual hash
  - camera model
  - dimensions
- Mark a file as duplicate of another file.
- Delete or hide a file through a reversible app action first.
- Correct taken date/time.
- Rename/resequence all photos affected by a date correction.
- Add, edit, merge, and remove tags.
- Filter by date ranges, people, places, events, and review status.

The UI should support switching the application language at setup and later from settings. Button text, labels, descriptions, validation messages, instructions, tooltips, and other visible UI strings should come from a localization store/resource system rather than being hard-coded in views. Language changes should not require rebuilding the archive database or rerunning preprocessing.

## Metadata editing rules
Manual metadata edits should first update the database. Writing changes back to files should be a separate explicit action.

When writing metadata:

- Prefer writing standard EXIF/XMP fields.
- Preserve original metadata where possible.
- Keep an operation log of every metadata write.
- Prefer XMP sidecars by default in v1 so originals are not modified. Embedded writes must be an explicit future option with backup/copy safety.
- Always test metadata writes on copied files, never originals.

## Duplicate detection
Phase 1 duplicate detection is exact only:

- Use SHA-256 hash.
- Files with the same hash are exact duplicates.
- Select canonical file using deterministic rules:
  1. supported image over unsupported when applicable
  2. better metadata completeness
  3. longer original path/folder context if useful
  4. stable lexical path ordering as final tie-breaker

Phase 2 may add perceptual similarity, but it must not auto-delete files. Similarity is only a review aid.

## Safety and transaction rules
Before moving/copying files:

- Ensure output path is not inside input path unless explicitly allowed.
- Ensure there is enough disk space.
- Detect filename collisions before writing.
- Write a manifest first.
- Prefer copy-then-verify-hash-then-optionally-delete-source over direct move.
- Never overwrite existing files unless the manifest says it is safe and user approved it.

## Testing requirements
Always run the affected tests after making changes. If affected tests fail, fix the issues before handing off. If a change exposes missing coverage, add tests for the expected behavior plus negative and edge cases before considering the task complete.

The solution should build and test without warnings and without known external package vulnerabilities. Upgrade, replace, or remove vulnerable NuGet packages instead of suppressing vulnerability warnings by default. Code warnings should be fixed. If a warning cannot be removed for a defensible reason, handle it in a narrow, documented way and add/keep tests that prove the behavior remains controlled.

Add tests for:

- SHA-256 duplicate grouping.
- Date inference priority.
- Decade/year folder generation.
- Same-day sequence numbering.
- Collision handling.
- Unsupported file handling.
- Dry-run manifest generation.
- Re-running preprocessing on the same input.
- Manual correction causing resequencing.
- Metadata read/write wrapper behavior using fixture copies.

Use golden/snapshot tests for output plans.

## Non-goals for the first version
Do not build these in v1 unless the core flow is stable:

- Cloud sync.
- Face recognition.
- AI auto-tagging.
- Automatic deletion of visually similar images.
- Multi-user collaboration.
- Mobile app.

## Suggested milestones
### Milestone 1 — CLI preprocessing
- Recursive scan.
- Hashing.
- Metadata read.
- Date inference.
- Dry-run output plan.
- Copy/organize execution.
- Manifest and logs.
- Replace C# preprocessing with standalone Rust CLI flow: C# starts `Rust-preprocessor.exe`, passes input/output/options, Rust writes `manifest.json`, and C# imports the manifest into EF Core SQLite.

### Milestone 2 — Local database
- SQLite schema.
- Import scan results.
- Store metadata, hashes, paths, duplicate groups, and operation logs.

### Milestone 3 — Review UI
- Avalonia gallery.
- Photo detail view.
- Video detail/playback and `.mp4`/`.avi` review/edit support.
- First-frame thumbnail generation for supported videos.
- Date correction.
- Tag editing.
- Duplicate marking.
- Separate view logic from viewmodels/controllers/application services so views can be swapped or redesigned without affecting behavior.
- Localization infrastructure for switchable application language and non-hard-coded UI strings.

### Milestone 4 — Search/filter
- Date range filtering.
- Tag filtering.
- Review status filtering.
- Similar/nearby image view.

### Milestone 5 — Metadata write-back
- Explicit write-back command.
- Backup/copy safety.
- EXIF/XMP update tests.

## Current open implementation tasks

These are known remaining tasks and should not be treated as completed:

- Replace the current C# preprocessing implementation with the standalone Rust CLI and manifest-only app import flow.
- Add a manifest reader/importer in C# so external C# CLI and future Rust preprocessing can share the same durable contract.
- Add full-resolution image inspection in Edit with pan/zoom, fit-to-window, EXIF orientation preservation, and guarded memory usage for very large images.
- Centralize visible UI strings in localization resources or an explicit language store, then add runtime language switching from setup and settings.
- Continue failure-path hardening beyond current coverage:
  - CLI option parsing should reject missing option values and unknown/conflicting arguments clearly.
  - External preprocessor cancellation, timeout, stdout/stderr draining, and non-zero exit diagnostics need broader regression coverage.
  - Interactive LibVLC video playback needs more tests around corrupt videos, missing codecs, replay/end state, seek failures, and resource disposal.
  - Settings and local app-data files need more corrupt/partial-write recovery tests.
  - GUI automation or screenshot tests should cover setup progress, thumbnail progress, Home filters/cards, Edit responsive layout, and in-app video playback.
- Add embedded EXIF/XMP metadata write-back only as an explicit future option with backup/copy safety; keep XMP sidecars as the default.
- Consider pushing more Home filtering/sorting into SQLite if very large archives make in-memory date sorting too slow.

## Coding guidance for agents
When implementing code in this repository:

1. Keep domain logic in `PhotoArchive.Core`.
2. Do not put file system calls directly in UI code.
3. Do not put ExifTool calls directly in domain code.
4. Add tests for every rule that changes filenames, dates, duplicate handling, or file movement.
5. Keep UI behavior behind viewmodels/controllers/application services. Views should bind to state and commands and must remain replaceable.
6. Prefer small services with explicit interfaces:
   - `IFileScanner`
   - `IFileClassifier`
   - `IHashService`
   - `IMetadataReader`
   - `IMetadataWriter`
   - `IDateInferenceService`
   - `IOutputPlanner`
   - `IArchiveExecutor`
   - `IThumbnailService`
   - `ITagRepository`
7. Visible UI strings should come from localization resources or another explicit language store, not from hard-coded control text.
8. Do not introduce known vulnerable external packages. Package upgrades or replacements must be verified with restore/build/test output and, where practical, `dotnet list package --vulnerable`.
9. Do not leave compiler/analyzer/build warnings unresolved unless they are narrowly documented, intentionally controlled, and covered by relevant tests.
10. Any operation that changes files must produce an `OperationLog` entry.
11. Any operation that changes date metadata must create a `ManualCorrection` entry.
12. Do not add AI/ML features until deterministic preprocessing and manual review are reliable.
13. Prefer clarity over cleverness.
14. If uncertain, preserve the file and mark it `NeedsReview`.

## UI implementation rules

Future UI work must keep Avalonia views in XAML:

1. Define windows, pages, dialogs, and reusable visual components in Avalonia XAML (`.axaml`), not by constructing layouts programmatically in C#.
2. Treat HTML/CSS files under `/design` as design mockups and specifications only.
3. When given an HTML/CSS mockup, translate the design into Avalonia-native XAML controls and styles.
4. Do not render design HTML at runtime and do not use `WebView` unless explicitly requested.
5. Use MVVM-friendly bindings and commands for displayed values, lists, selections, and user actions.
6. Keep code-behind minimal. It may coordinate platform APIs such as file pickers, dynamic media rendering, and existing application service calls, but it must not contain business logic.
7. Put shared visual decisions such as colors, spacing, typography, borders, corner radii, and state colors in shared Avalonia styles/resources.
8. Prefer reusable `UserControl` components over duplicated XAML for repeated UI patterns such as photo cards, metadata panels, tag editors, duplicate views, timelines, setup summaries, and unsupported-file rows.
9. Avoid hardcoded sample data in views. Views should bind to existing view models, observable collections, or explicit design-time-only constructors.
10. Preserve backend/preprocessing behavior when refactoring UI structure.

## Example output naming
For three photos taken on 2007-04-14:

```text
20070414 - 1.jpg
20070414 - 2.jpg
20070414 - 3.jpg
```

Ordering should be by exact capture timestamp when available. If only date exists, use stable fallback ordering.

## Manifest requirements
Every preprocessing run should output a JSON manifest containing:

- app version
- run timestamp
- input root
- output root
- settings used
- every source file
- hash
- detected media kind
- inferred date and confidence
- planned destination
- duplicate group id if applicable
- execution result
- error, if any

This manifest is part of the archive and should be stored permanently.
