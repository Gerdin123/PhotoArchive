# Handoff For Next Session

Last verified: 2026-12-06.

Documentation updated: 2026-12-06.

## Approved Implementation Checkpoint

This checkpoint supersedes older pending-work descriptions below. The local, ignored `docs/implementation-plan-temporary.md` contains the complete approved implementation sequence and product decisions.

- Versioned and legacy manifest import, strict CLI parsing, the Windows Rust executable, dry-run approval for all three engines, and external-runner cancellation/timeout hardening are implemented. External engines hand back manifests for app-side transactional import. Force-clean stages the old archive and restores it on failure while retaining audit artifacts.
- Full-resolution inline image inspection is implemented with pan, zoom, fit, physical 1:1, orientation handling, and a separate bounded-memory decoder backed by a disk pixel cache. All supported extensions have region-read tests, including synthetic HEIC/HEIF fixtures.
- English/Swedish runtime localization is implemented. Setup and the application menu persist and share the language choice; first launch uses supported system language or English. Open pages, filters, unsaved edits, and media remain in place when switching.
- GUI tests now live in `tests/PhotoArchive.Gui.Tests`, using Avalonia headless controls on their UI dispatcher. Existing application/core/integration tests remain in their original test projects.
- Edit now follows `design/edit-page-mockup.html` in native XAML, with reusable collapsible panels, a compact information strip, detailed metadata, inline feedback, and the existing zoom controls. Keyboard interaction tests exercise the review commands and panel restoration at 720, 960, 1280, and 1600 pixels. MP4/AVI media surfaces survive layout changes. Rendered screenshots were inspected at narrow and wide sizes.
- Video playback state now lives behind a session interface and a viewmodel. Native errors, missing sources/codecs, first-frame timeout, failed seeks, and stale callbacks preserve the poster and allow click-to-retry. Frames are coalesced, native buffers and row pitches meet LibVLC alignment requirements, and disposal synchronizes with frame copies. The native Windows tests play generated MP4/AVI color patterns with audio, pause, seek, replay, and release source files; GUI tests verify localized inline errors and corrupt poster fallback.
- Settings now use flushed temporary documents, durable valid backups, and atomic primary replacement. Corrupt/incomplete primary documents recover from a valid backup or defaults without rewriting evidence during load. A localized dismissible banner shows recovery and the log location. Older flat settings and Unicode byte-order marks remain readable. File logging falls back to a temporary directory if the normal local app-data log folder is unavailable.
- Windows GUI regression coverage includes eighteen reviewed screenshot baselines for setup, approval/progress/thumbnails/summary, Home filters/cards/date ranges, responsive Edit, metadata confirmation, tag management, restore, and video poster/playing states. Keyboard tests exercise approval, decline, and cancellation; native playback and Edit command tests remain part of the same suite. Rendering caught and fixed a squeezed Home archive header and unresolved binding diagnostics over a tag placeholder. See `docs/gui-regression-tests.md` for baseline review and update instructions.
- Edit now defaults to XMP sidecar export and offers separately confirmed EXIF/XMP embedding for managed JPEG copies. Verified backups, owned staging files, free-space and hash checks, atomic replacement, durable operation records, and interrupted-write recovery protect originals. ExifTool values use JSON and paths use a UTF-8 argument stream; Swedish, Japanese, and multiline values round-trip safely. Existing unrelated sidecar fields, embedded metadata, orientation, and decoded pixels are preserved. See `docs/metadata-policy.md` for recovery details and limitations.
- Archive-wide tag management opens beside Edit's current tags. Rename/retype, confirmed merge/delete, overlap removal, destination-type preservation, and photo attachment use audited SQLite transactions. Home reloads selected tag names/types and drops removed tag filters. The manager preserves unsaved photo fields and the media surface. See `docs/tag-management.md`.
- Home has inclusive optional date-range controls using the computer's local calendar days. Ranges intersect with the existing year/decade period; year-over-decade precedence is retained. Invalid input preserves the displayed page and applied chips. Cards and period suggestions now use local dates consistently. See `docs/home-date-ranges.md`.
- Delete/restore now preserves originals when no safe managed copy exists, stores the prior path/status in an audit, verifies copied bytes before source removal, and recovers interrupted transfers. Restore is available from Edit after including deleted files in Home. Occupied paths use archive naming rules; legacy records are handled conservatively. Active video sessions and pending image opens are closed before transfer, and failed actions reopen the preview. Deleted records must be restored before date/duplicate changes. See `docs/delete-and-restore.md`.
- Home now filters, sorts, counts, and selects pages in SQLite, with exact UTC tick indexes, local-calendar predicates, matching path collations, bounded read caching, and recycled gallery controls. The 50,000-file benchmark passes the 250 ms p95 target, including middle/last-page jumps and rendering. See `docs/home-performance.md` for measurements, reproduction, and scope.
- Latest full verification: 502 .NET tests and 15 Rust tests passed with no skipped tests or build warnings. December 6 advisory checks found no NuGet findings or OSV findings across all 67 locked Rust registry packages. Changed source and synthetic screenshots passed privacy and metadata checks. GUI fixture cleanup now awaits image decoder shutdown before deleting test files.
- A CLI integration test now starts the already-built CLI instead of running a nested build. Its redirected reads have a timeout, and it stops the process tree on a timeout; this prevents an MSBuild server from holding test output pipes open after the CLI exits.
- The fifteen approved implementation tasks are implemented and verified on Windows. The Rust HEIC/HEIF thumbnail gap is closed: Rust requests bounded oriented pixels from the packaged image decoder, then owns JPEG encoding, analysis, publication, and manifest results. The 32-megapixel HEIC, Unicode paths, corrupt media, missing helpers, output validation, and deadlines have coverage. Video posters still avoid native decoding.
- Replaced the unmaintained `chrono` library with `time`, preserving RFC 3339 manifest dates, precision, offsets, and the previous daylight-saving ambiguity policy. Rust tests cover these contracts; the C#/Rust shared fixture comparison passes. The OSV maintenance advisory is resolved without suppression.
- The Windows self-contained publish includes both CLI choices. A package smoke test found and fixed the C# CLI's runtime setting; it now shares the bundled runtime. `scripts/verify-windows-package.ps1` verifies the packaged Rust approval flow/HEIF decoder/JPEG/hash preservation and the packaged C# CLI's SQLite import. See `docs/rust-preprocessing.md` for commands and decoder limits.

## Current Status

PhotoArchive has been rebuilt around the `AGENTS.md` direction rather than the obsolete API/Angular/import/cleaner implementation. Milestones 1 through 5 are implemented in the new solution layout:

- `src/PhotoArchive.Core`: domain models and deterministic preprocessing rules.
- `src/PhotoArchive.Infrastructure`: filesystem adapters, ExifTool fallback reader, manifest/log writing, EF Core SQLite persistence, and XMP sidecar write-back.
- `src/PhotoArchive.Cli`: preprocessing, database import, and metadata write-back commands.
- `src/PhotoArchive.App`: Avalonia desktop review UI.
- `tests/PhotoArchive.Core.Tests` and `tests/PhotoArchive.IntegrationTests`: core and integration coverage.

The old implementation directories are deleted in the working tree. Do not restore them unless explicitly asked.

## Key Decisions

- Decade folders are strict calendar decades only: `1990-1999`, `2000-2009`, `2010-2019`.
- Data access is EF Core with SQLite. Schema changes should use migrations.
- Metadata write-back is sidecar-first in v1. The current writer creates `.xmp` files and does not modify originals.
- Preprocessing is deterministic and traceable through JSON manifests and operation logs.
- Duplicate detection is exact SHA-256 only. Similarity is review aid behavior, not deletion automation.
- The Avalonia UI has three views:
  - directory setup and preprocessing,
  - paged directory home,
  - image metadata edit/review.
- The Avalonia views are implemented as separate components: `SetupPage`, `HomePage`, and `EditPage`; `MainWindow` should remain a navigation shell.
- `.mp4` and `.avi` files are now classified as `SupportedVideo`, copied into dated `Photos` folders with their original filenames, imported into SQLite, visible in Home by default, editable for tags/date/status, given generated thumbnails, and streamed with audio inside the Edit page through the in-app video player instead of the OS default program. The generated thumbnail is shown as the poster frame before playback starts. The video surface toggles play/pause on click, the player shows duration plus a seek slider for skipping forward/backward, and clicking again after playback ends replays from the beginning.
- Video thumbnails generated during preprocessing use deterministic SkiaSharp poster images, not native video decoding, so malformed/unreadable videos cannot crash bulk preprocessing.
- Images and videos can be soft-deleted from Edit. Soft delete marks the database row `Deleted`, hides it from default Home results, moves the managed archive copy under a `Deleted/` folder beside the SQLite database, and writes a `SoftDelete` operation log without overwriting existing deleted files. This keeps the cleaned output image/video folders limited to files the user has kept.
- Interactive video playback uses LibVLC memory rendering into app-owned image buffers. It must not create native child-window video hosts, visible helper windows, or OS default-player windows. Bulk preprocessing must keep using generated posters rather than LibVLC/native video decoding.
- Unsupported technical camera/index sidecar files with `.info`, `.pe3`, and `.pe4` extensions are routed under `Unsupported/TechnicalMetadata/<date bucket>/...` or `Unsupported/TechnicalMetadata/UnknownDate/...`, keeping them separate from more human-consumable unsupported files.
- New preprocessing direction: replace the C# preprocessing implementation with a standalone Rust CLI executable. The C# app should start `Rust-preprocessor.exe`, pass input/output paths and options, let Rust perform preprocessing and write `manifest.json`, then read that manifest to build/update the EF Core SQLite database.
- A temporary setup-screen preprocessor selector now exists for new empty archives. It supports separate runner implementations for the current in-process C# preprocessor, an external C# CLI preprocessor path, and a future Rust CLI path. The setup service calls the selected runner through `IPreprocessorRunner`, so each implementation owns its own preprocessing details.
- The C# CLI path launches `PhotoArchive.Cli` with input/output/database/execute arguments, reports progress back to setup, copies files, imports SQLite results, and generates thumbnails as part of preprocessing. The Rust option fails clearly until `Rust-preprocessor.exe` is available.
- The next preprocessor bridge step is to add manifest import in the app so both external C# CLI and Rust CLI can follow the same contract: external preprocessor writes a manifest, app imports that manifest into SQLite.
- UI logic is separated from concrete Avalonia views into bindable viewmodels plus application services. Setup, Home, and Edit keep state, commands, filtering, paging, progress, tags, duplicate actions, hide/delete, and date correction outside the concrete controls; page code-behind is limited to Avalonia-specific adapters such as file pickers, responsive layout, suggestion-control wiring, and preview/media control creation.
- Future UI pages should follow the same pattern: keep Avalonia views as XAML bindings/rendering only, put user actions and state transitions in viewmodels/controllers/application services, and preserve a replaceable surface for redesigned views.
- The current UI can remain in the program while a redesigned UI is developed. New behavior should continue to be added behind replaceable state/command surfaces so either UI can consume it.
- Visible text should be localizable. Button text, labels, descriptions, instructions, validation messages, and tooltips should come from a language/resource store, and the selected language should be changeable later without rerunning preprocessing or rebuilding the archive database.
- Home media-type and sort dropdowns must remain separate. The media selector owns `All`, `Images`, and `Videos`; the sort selector owns `ReviewSortMode` values. The sort selection is null-safe during Avalonia binding transitions and defaults back to date ascending.
- Date inference treats filename dates as usable evidence only when exactly one unambiguous filename date is present. Multiple filename dates fall back to lower-priority evidence.
- Output planning rejects analyzed files that are missing a SHA-256 content hash before destination planning. Output-plan validation reports missing source files as validation errors instead of throwing while calculating required copy size.

## Verification Commands

Run all tests:

```powershell
dotnet test PhotoArchive.slnx
```

Run a build:

```powershell
dotnet build PhotoArchive.slnx
```

Current verified result:

- `dotnet test PhotoArchive.slnx --no-restore`
- 159 passing tests total.
- `PhotoArchive.Core.Tests`: 55 passed.
- `PhotoArchive.IntegrationTests`: 104 passed.

## Recent Test Expansion

The test suite now covers positive, negative, and edge cases for:

- EXIF/XMP/date filename/filesystem date inference priority.
- Ambiguous filename dates are rejected and fall back to lower-priority evidence.
- Implausible date rejection and boundary years.
- Strict calendar decade buckets.
- Supported image naming and same-day sequencing.
- Output planning rejects missing content hashes before generating destinations.
- Supported `.mp4`/`.avi` classification, original-name video routing under `Photos`, default review visibility, stable generated video posters, and Edit-page in-app video playback.
- Technical unsupported routing for `.info`, `.pe3`, and `.pe4` files under `Unsupported/TechnicalMetadata`.
- Unknown date routing.
- Duplicate routing and canonical selection rules.
- Planned collision resolution.
- Recursive scanning order.
- Image signature classification and unsupported extensions.
- Output path validation, existing destination validation, and archive executor non-overwrite behavior.
- Missing source files are reported by output-plan validation without throwing.
- Hash mismatch handling after copy.
- Archive execution records missing-source failures, reports progress, and continues with later operations.
- Dry-run manifest contents and enum names in JSON.
- EF Core import/re-import behavior.
- Metadata write-back sidecar creation, missing date rejection, missing target skips, corrected-only mode, and write-all mode.
- Metadata write-back records writer failures while continuing later files and propagates cancellation without writing false failure logs.
- Directory setup preprocessing, reuse of existing database, missing input rejection, and output-inside-input rejection.
- Directory setup can run preprocessing through the external C# CLI path, persists the selected temporary preprocessor engine in local setup settings, and routes all preprocessor options through separate `IPreprocessorRunner` implementations.
- C# CLI preprocessing reports progress phases back to setup and owns thumbnail generation instead of relying on app-side post-processing.
- Directory setup defaults derive `<selected folder>cleaned` beside the selected input folder and place `photoarchive.db` inside that cleaned folder. The setup UI uses native folder/file pickers.
- Directory setup remembers the last selected input, output, and database paths in local app data (`PhotoArchive\settings.json`) and restores them when the Directory page opens.
- Directory setup has an explicit force-clean option that deletes the selected SQLite database files and PhotoArchive-managed output folders (`Photos`, `Duplicates`, `Unsupported`, `Manifests`, `Thumbnails`) before rerunning preprocessing. It rejects force-clean when output or database paths are inside the original input folder.
- Force-clean also rejects any original/cleaned folder overlap in either direction, including the dangerous case where the cleaned output folder is a parent of the original input folder.
- Application logging writes daily text logs under local app data (`PhotoArchive\Logs`) by default, and the setup view displays the log folder path.
- Directory preprocessing reports UI progress with phase, percentage, files found, processed count, elapsed time, and ETA.
- Preprocessing skips thumbnail/system artifacts such as `Thumbs.db`, `.thm`/`.THM`, `THM_*.jpg`, `thumb.jpg`, and `thumbnail-*` files before planning/importing, so they do not appear in the review UI.
- Avalonia page controls are no longer reused across navigation; each page component owns its own controls to avoid visual-parent conflicts.
- Home page filters are preserved while navigating away and back. Year and decade inputs show prefix-based suggestions from dates present in the archive. Tag filtering uses an unselected-tag dropdown plus active removable tag chips, with AND semantics across selected tags.
- Home renders photos as a manually populated wrapping card grid with low-resolution image previews, filename, date, and tags. Edit review lists also render low-resolution image previews as the primary visual.
- Preview decoding is best-effort and falls back to a placeholder for corrupt or unsupported image data instead of crashing.
- Home defaults to supported, non-deleted, non-duplicate image cards. Unsupported/unknown files, deleted/hidden rows, and duplicates are opt-in through explicit Home controls.
- Home page totals no longer have the previous 5000-row cap. The page label distinguishes currently visible filtered photos from archive summary counts for supported, duplicate, unsupported, and deleted rows.
- Duplicate files are excluded from Home by default. Home has an `Include duplicates` checkbox and a duplicate-only filter; Edit no longer shows duplicate group entries by default.
- Review repository paging, filters, sorting, details, related photo reasons, tag add/remove idempotency, date correction with missing metadata, duplicate marking failures, and hide behavior.
- Manual date correction now resequences affected supported-image archive paths for the old and new days, physically renames already-copied output files when present, detects destination collisions, and records resequence operation logs.
- Directory setup generates thumbnail cache entries behind `IThumbnailService` and `IVideoThumbnailService`, persists thumbnail paths/status, and force-clean removes PhotoArchive-managed `Thumbnails` output.
- Directory setup reports thumbnail generation as its own progress phase with a dedicated progress bar, progress text, elapsed time, and ETA.
- Thumbnail generation now uses SkiaSharp for images and deterministic generated posters for supported videos. Valid supported media produce bounded JPEG thumbnails/posters, corrupt images are recorded as thumbnail failures without blocking preprocessing, and opening an existing archive regenerates missing/failed thumbnails.
- Malformed video bytes still generate deterministic preprocessing posters without video decoding. Missing video thumbnail sources are recorded as thumbnail failures while later candidates continue. The C# CLI execute path has regression coverage proving malformed video thumbnail generation exits `0`, not failed-operation exit code `3`.
- Image preview and thumbnail decode paths normalize EXIF orientation consistently without applying orientation twice.
- The Avalonia shell, setup page, Home page, Edit page, and photo cards now have lightweight styling. Home filters wrap dynamically, and Edit switches between side-by-side and stacked layouts based on available width.
- Review UI colors now use a shared `UiTheme` helper for common backgrounds, borders, text, and selected states instead of duplicating brush literals across pages.
- Related-photo scoring uses persisted average color and perceptual hash metadata. Thumbnail generation now extracts and persists average color and a stable 64-bit grayscale perceptual hash for valid supported images.
- A lightweight Avalonia smoke test constructs and initializes the Directory, Home, and Edit page flow.
- Avalonia smoke coverage verifies Home media-type and sort dropdown bindings do not cross-wire `All` into `ReviewSortMode` and tolerate null sort selection.
- A representative golden manifest test compares full normalized preprocessing JSON.

The manifest writer was also updated to serialize enum values as names instead of numbers, which makes the permanent manifest more readable and audit-friendly.

## Useful Run Commands

Dry-run preprocessing:

```powershell
dotnet run --project src\PhotoArchive.Cli\PhotoArchive.Cli.csproj -- --input "E:\Photos\Input" --output "E:\Photos\Output"
```

Execute preprocessing and copy files:

```powershell
dotnet run --project src\PhotoArchive.Cli\PhotoArchive.Cli.csproj -- --input "E:\Photos\Input" --output "E:\Photos\Output" --execute
```

Persist preprocessing into SQLite:

```powershell
dotnet run --project src\PhotoArchive.Cli\PhotoArchive.Cli.csproj -- --input "E:\Photos\Input" --output "E:\Photos\Output" --db "E:\Photos\photoarchive.db"
```

Run metadata sidecar write-back:

```powershell
dotnet run --project src\PhotoArchive.Cli\PhotoArchive.Cli.csproj -- --write-metadata --db "E:\Photos\photoarchive.db"
```

Run the Avalonia app:

```powershell
dotnet run --project src\PhotoArchive.App\PhotoArchive.App.csproj -- --db "E:\Photos\photoarchive.db"
```

## Known Gaps

- Preprocessing is still implemented in C#. A temporary external C# CLI bridge exists for comparison, but the Rust CLI replacement and manifest-only handoff contract have not been implemented.
- UI redesign has not started.
- Runtime language switching/localization storage is not implemented; visible UI text is not yet centralized.
- Metadata write-back only writes XMP sidecars. Embedded EXIF/XMP writes should remain a future explicit option with backup/copy safety.
- UI smoke coverage exists, but no full GUI automation, responsive-layout assertions, or screenshot verification has been added for the Avalonia UI.
- Edit preview currently uses generated thumbnails/preview-sized bitmaps. Some images are hard to inspect because full-resolution viewing is not implemented.
- Failure-path hardening is improved but not complete. Remaining useful targets include CLI option parsing for missing values/unknown flags, external preprocessor cancellation and stdout/stderr draining, LibVLC playback failures with corrupt or unsupported videos, settings-file partial-write recovery, and end-to-end GUI automation.

## Suggested Next Work

1. Implement full-resolution image viewing:
   - add a full-resolution view mode in Edit for supported images,
   - support pan/zoom and fit-to-window without downsampling away important detail,
   - keep generated thumbnails for lists/cards, but use the managed archive copy or original-resolution decoded image for detailed inspection,
   - preserve EXIF orientation and avoid loading huge images in a way that freezes or crashes the UI.
2. Continue the preprocessor bridge toward a standalone Rust CLI:
   - add a manifest reader/importer in C# so the app can build/update SQLite from a manifest written by an external preprocessor,
   - switch the external C# CLI setup path to manifest-only import through the app,
   - create `PhotoArchive.Preprocessor` as a Rust CLI project,
   - define the CLI contract for input path, output path, dry-run/execute mode, force-clean/options, and manifest destination,
   - move deterministic scan/classify/hash/duplicate/metadata/date inference/planning/execution/manifest work behind the Rust executable,
   - have C# invoke `Rust-preprocessor.exe`,
   - keep manifest schema compatibility and golden manifest coverage.
3. Redesign the UI:
   - keep the current UI available until the redesigned UI reaches feature parity,
   - verify that both UIs use the same application services and database behavior.
4. Add localization/runtime language switching:
   - centralize all visible text in localization resources or another explicit language store,
   - allow language selection during setup and later from settings,
   - update labels, buttons, descriptions, instructions, validation messages, and tooltips without rebuilding the archive or rerunning preprocessing.
5. Add GUI automation or screenshot verification for the Avalonia three-view flow, including the setup progress stage, thumbnail progress row, Home wrapping filters/cards, Edit responsive layout, and in-app video playback.
6. Add embedded metadata write-back as a future explicit option with backup/copy safety, keeping XMP sidecars as the default.
7. Continue exception/failure-path tests:
   - harden CLI option parsing for missing option values and unknown/conflicting arguments,
   - expand external preprocessor runner tests for cancellation, timeout cleanup, stdout/stderr draining, and diagnostics,
   - cover LibVLC playback failures and resource disposal for corrupt/unsupported videos,
   - add corrupt/partial settings-file recovery tests.
8. Consider pushing more Home filtering/sorting into SQLite if very large archives make the current deterministic in-memory date sorting too slow.
