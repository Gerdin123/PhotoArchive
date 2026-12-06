# Metadata Policy

Metadata is evidence. It is not automatically trusted as the final truth.

## Date Inference Priority

Use this order when inferring capture date:

1. `EXIF:DateTimeOriginal`
2. `EXIF:CreateDate`
3. `XMP:DateCreated`
4. Unambiguous filename date patterns
5. File system created/modified dates
6. Unknown date bucket

## Confidence

- `High`: EXIF/XMP capture date exists and is plausible.
- `Medium`: date came from an unambiguous filename or future nearby-photo inference.
- `Low`: date came only from file system timestamps.
- `Unknown`: no reliable date was found.

File system timestamps must not be treated as high-confidence capture dates, especially for imported, copied, or CD-burned archives.

## Manual Corrections

Manual corrections are written to the local database first. Writing back to EXIF/XMP must be a separate explicit action, must produce an operation log entry, and should operate on copies or sidecars when embedded writes are risky.

## Write-Back

The v1 write-back path is sidecar-first. `PhotoArchive.Cli --write-metadata --db <file>` writes XMP sidecars for manually corrected supported images by default. It writes `exif:DateTimeOriginal`, `xmp:CreateDate`, and `xmp:MetadataDate` from the database value and records each attempt in `OperationLog`.

Edit defaults to **Write XMP sidecar**, using the saved title, date, and tags. It requires a distinct managed image copy. Unknown dates remain unknown; title and tags can still be exported. Existing sidecar fields outside the explicitly edited properties are preserved. Invalid XML and external entities are rejected without replacing the old sidecar.

Edit also offers **Embed EXIF/XMP in JPEG...**, followed by a separate confirmation. This is available only for managed `.jpg`/`.jpeg` images. It writes EXIF capture/create dates and their offsets, EXIF ImageDescription, XMP capture/create dates, XMP title, and XMP subject tags through ExifTool. Other metadata and encoded image data are preserved. No embedded option is exposed in setup or the CLI. Metadata values use a JSON import and paths use a UTF-8 argument stream, including Windows Unicode paths; user values cannot become ExifTool options.

## Backup, publication, and recovery

`ManagedMetadataWriteService` rejects missing copies, original-path targets, deleted/non-image records, symbolic links/junctions, and ambiguous Windows paths. Both sidecar and embedded edits have a durable `OperationLog` record before file changes. An existing destination is copied to `MetadataBackups/<archive-file-id>/<operation-id>.<extension>` beside the SQLite database, flushed, and verified by SHA-256. Edits are made in an owned staging file beside the destination; embedded fields are read back and checked before publication.

The destination and source hashes are checked again, then the staging file is moved or atomically replaces the previous destination. Replacement retains an additional rollback copy until the database records success. A database commit failure restores the previous bytes. Backups are retained, and date write-back creates a `ManualCorrection` entry. The source scan hash and size remain provenance; the operation's JSON audit stores the before/after hashes of the exported file.

Opening the archive recovers interrupted `Prepared` operations. Recovery restores a verified old copy, or removes a newly created sidecar, only when the current bytes match the recorded expected write. Changed targets, invalid recovery paths, or damaged backups are left in place and marked `RecoveryRequired`, with a separate failure log. Further metadata writes to that managed file are blocked until the recovery is resolved. The audit's backup path identifies the retained copy for manual inspection; never overwrite a conflicting external edit blindly.

All metadata tests work on disposable fixture copies. Originals remain unchanged in both success and failure cases. XMP sidecars remain the default.
