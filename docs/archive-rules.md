# Archive rules and manifest contract

Read this for preprocessing, output paths, duplicates, collision handling, or manifest/import changes. Date evidence and confidence are defined in [metadata policy](metadata-policy.md); engine/process details are in [Rust preprocessing](rust-preprocessing.md).

## Deterministic pipeline

1. Recursively scan in stable order and classify by extension and detected MIME/signature.
2. Compute SHA-256 for each included file. Reject missing hashes before planning.
3. Group exact duplicates and choose a deterministic canonical file.
4. Read metadata for supported media and infer capture dates separately.
5. Generate a plan without copying/moving media. Validate paths, space, collisions, missing sources, and unsupported cases.
6. Persist the preview manifest. Execute only after dry-run approval and revalidation of the approved plan and source state.
7. Prefer copy-then-verify-hash execution, preserving originals. Retain the final manifest and operation log, including individual failures.
8. For external engines, validate the completed manifest and import into SQLite transactionally. Copy/validation failures preserve evidence and leave the review database unchanged.

Settings, source facts, ordering, and collision rules must produce the same plan on repeated runs. Run timestamps and execution results are audit facts, not a reason to change destinations. Existing destinations must not be overwritten silently on rerun.

Recognized thumbnail/system artifacts are excluded before planning/import, including `Thumbs.db`, `.thm`, `THM_*.jpg`, names ending in `thm.jpg`, `thumb.jpg`, and `thumbnail-*`. Keep this filtering explicit in [PreprocessingFileFilter](../src/PhotoArchive.Core/Preprocessing/PreprocessingFileFilter.cs) and parity fixtures; do not generalize it into deletion of other unsupported files.

## Exact duplicates

Use content hashes, never filenames, size alone, or timestamps alone. Prefer canonical files in this order: supported image, supported video, metadata completeness, longer original path context, then stable lexical path ordering. The precise comparator lives in [OutputPlanner](../src/PhotoArchive.Core/Preprocessing/OutputPlanner.cs) and must agree with Rust.

Duplicates retain their original filenames by default, subject to explicit collision resolution, and record their group and canonical source. Perceptual hashes, average color, nearby dates/folders, camera, dimensions, and shared tags may suggest related photos; they must not automatically merge or delete them.

## Output paths

```text
Output/
  Photos/
    2000-2009/
      2007/
        20070414 - 1.jpg
        20070414 - 2.jpg
    UnknownDate/
  Duplicates/
    2000-2009/2007/<original filename>
    UnknownDate/<original filename>
  Unsupported/
    TechnicalMetadata/
      2000-2009/2007/<original filename>
      UnknownDate/<original filename>
    2000-2009/2007/<original filename>
    UnknownDate/<original filename>
  Thumbnails/
  Manifests/
    preprocessing-YYYYMMDD-HHMMSS.json
    operations-YYYYMMDD-HHMMSS.log
```

- Decades are strict calendar decades: `1990-1999`, `2000-2009`, `2010-2019`, `2020-2029`. Never introduce 11-year buckets.
- Dated supported media use `yyyyMMdd - n.ext`. Order canonical media by capture timestamp, then original path and hash; numbering starts at 1 for each day. Current C# planning includes images and supported videos in the same sequence.
- Unknown-date supported media use the existing stable hash-derived name under `Photos/UnknownDate`. Do not invent dates to avoid this bucket.
- Unsupported files retain their filenames and use date buckets when possible. Route `.info`, `.pe3`, and `.pe4` case-insensitively beneath `Unsupported/TechnicalMetadata/` before the date bucket.
- Resolve planned name collisions with stable suffixes and record destinations. Check actual disk collisions again before execution; planned reservation is not permission to overwrite an existing file.
- Date corrections must resequence affected old/new days, detect collisions, preserve original files, and record `ManualCorrection` and file-operation audits. See [delete/restore](delete-and-restore.md) for managed transfers and restoration naming.

## Durable JSON handoff

The authoritative serialized types are [PreprocessingManifest](../src/PhotoArchive.Infrastructure/Manifest/PreprocessingManifest.cs) and [ManifestFileRecord](../src/PhotoArchive.Infrastructure/Manifest/ManifestFileRecord.cs). Read these before changing fields; do not maintain a separate copied schema in agent instructions.

The current schema is version 1. Preserve legacy version-0 support and named enum serialization. Every run carries app/schema versions, run timestamp, input/output roots, settings, and every included source file. Each file retains its hash, classification, date/confidence/source, planned destination, duplicate/canonical references, execution result, and error. The current contract also carries file size/date evidence, thumbnail status/path/errors, average color, and perceptual hash when available.

The manifest is permanent archive data, not a disposable IPC response. The reader validates paths, required facts, and duplicate references, enriching legacy facts only from accessible sources. The importer validates before a transaction and preserves corrections and operation history on repeat imports. Cover missing sources, malformed manifests, changed input, rollback, repeat import, and C#/Rust fixture parity when changing this contract.

## Filesystem safety

Reject output-inside-input unless explicitly allowed by the supported option. Force-clean must reject overlap in either direction, stage the prior managed archive, retain audit artifacts, and restore staged data on failure. Never treat a generic cleanup request as permission to erase originals or arbitrary output content. Check source/target paths, free space, and existing destinations before app file mutations; retain failure evidence and mark uncertain records for review.
