# Review UI requirements

Read this for Avalonia views, review interactions, full-resolution inspection, or video playback. [Architecture](architecture.md) defines layer boundaries; feature documents linked below own their detailed behavior.

## Replaceable native views

- Define windows, pages, dialogs, and reusable visuals in Avalonia `.axaml`. Translate HTML/CSS under `/design` into native controls/styles; those files are specifications, not runtime pages. Do not add a WebView unless explicitly requested.
- Bind state, lists, selections, and commands to viewmodels/controllers/application services. Controls must not own preprocessing, database, tagging, date correction, duplicate, delete/restore, or metadata-write logic.
- Keep code-behind limited to platform/view coordination, such as pickers, responsive layout, and dynamic media rendering. Preserve behavior when replacing a view or building a second surface.
- Put colors, spacing, typography, borders, corners, and state styles in shared resources. Prefer reusable `UserControl` components for cards, panels, tags, timelines, duplicate views, and unsupported rows.
- Bind real state or explicit design-time constructors; no hardcoded runtime sample data. Navigation and responsive layout must preserve unsaved edits, filters, and media state without reusing controls across incompatible visual parents.
- All visible strings, including validation, instructions, tooltips, and errors, come from the language store. Preserve live English/Swedish switching from setup/settings, persisted preference, supported-system-language selection, and English fallback. See [localization](localization.md).
- Use the shared [product identity](product-identity.md) and icon. About opens modally without replacing the current archive page or saving/discarding edits.

## Setup and Home

Setup chooses the original folder, cleaned output folder, and local SQLite database. An empty database enters deterministic preprocessing with preview/approval; existing archives open for review. Keep Rust and both C# engines available. Show progress phases, counts, elapsed time/ETA, thumbnail progress, cancellation, timeout settings, completion/failure, and log location. Remember selected directories and recover settings as described in [settings recovery](settings-recovery.md).

Home uses a paged subset of the selected archive with cards/previews. Support browsing/filtering by date, decade/year, tags, duplicate state/group, review status, unprocessed/uncertain dates, media type, and search text; keep sorting separate from media selection. Unsupported, duplicate, and deleted records must remain accessible through explicit controls. Preserve filter state across navigation.

Use [Home date ranges](home-date-ranges.md) for inclusive local-calendar behavior and combined filters, [tag management](tag-management.md) for archive-wide changes, and [Home performance](home-performance.md) for SQLite ordering/paging parity and the 50,000-file benchmark target.

## Edit and inspection

- Show original/current paths, dates and confidence, dimensions/camera/video metadata, tags, duplicate status, and review status clearly.
- Support full-resolution inline pan/zoom, fit-to-window, and physical 1:1 inspection. Preserve EXIF orientation and use bounded memory/disk-backed isolated decoding, including TIFF and HEIC/HEIF. Handle corrupt media and cancellation while switching files without crashing the app.
- Preserve nearby photos by date/time and related-photo suggestions using source batch/folder, date, average color/perceptual hash, camera, dimensions, and tags. These remain review aids.
- Support manual duplicate marking, date/time correction with affected-day resequencing, tag attachment and archive-wide rename/retype/merge/delete, reversible deletion, and restore. See [archive rules](archive-rules.md), [tags](tag-management.md), and [delete/restore](delete-and-restore.md).
- Save corrections in SQLite before a separately requested metadata export. Keep XMP sidecars as default and the managed-JPEG embedding confirmation distinct. Preserve backup/recovery behavior in [metadata policy](metadata-policy.md).
- Verify narrow/wide layouts, keyboard commands, panel restoration, localized feedback, and retained unsaved edits. Use [GUI regression instructions](gui-regression-tests.md) for screenshot review; baseline updates require inspection.

## In-app video

Support `.mp4` and `.avi` review with audio/video playback, a visible poster before playback, duration, seek/scrub controls, replay, video metadata, tags, duplicate/review status, and date correction where metadata permits.

Clicking the video surface toggles play/pause without transport buttons over the video. After completion, the next click restarts from the beginning. Keep the poster and localized inline error available after corrupt media, missing codecs, failed seeks, or first-frame timeout; allow click-to-retry. Dispose sessions/buffers safely and ignore stale callbacks when switching files.

Normal playback must remain inside the app. Do not launch an OS default player, create a native child-window video host, or open visible helpers for extraction. Bulk preprocessing must use deterministic generated posters without native video decoding, so a malformed video cannot crash the preprocessing run. Interactive LibVLC tests and deterministic screenshot frames serve different purposes; run the checks relevant to the change.
