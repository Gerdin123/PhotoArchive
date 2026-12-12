# Architecture

PhotoArchive separates deterministic preprocessing from manual review. Preserve the contracts in [archive rules](archive-rules.md), [metadata policy](metadata-policy.md), and [UI guidelines](ui-guidelines.md).

## Layers

| Project | Responsibility |
| --- | --- |
| `PhotoArchive.Core` | Domain entities, date inference, duplicate selection, output planning, naming, and safety contracts. No filesystem, ExifTool, SQLite, or decoding adapters. |
| `PhotoArchive.Infrastructure` | Filesystem/hash services, ExifTool wrappers, EF Core/SQLite, manifest reader/writer/importer, image decoding/thumbnails, settings, and logging. |
| `PhotoArchive.Cli` | Command-line compatibility entry point for C# preprocessing, database import, and explicit XMP write-back. |
| `PhotoArchive.App` | Avalonia XAML views, bindable state/commands, navigation, setup orchestration and platform/media adapters. Business workflows remain in services. |
| `tests` | Core, App, Integration, and Windows GUI test projects. |

Use small explicit contracts such as `IFileScanner`, `IFileClassifier`, `IHashService`, `IMetadataReader`, `IMetadataWriter`, `IDateInferenceService`, `IOutputPlanner`, `IArchiveExecutor`, `IThumbnailService`, and `ITagRepository`. Metadata extraction, inference, hashing/duplicate selection, planning, and execution stay separate. Dependencies point from adapters toward Core contracts.

## Preprocessing and persistence

The app and CLI use the shared C# engine for deterministic planning, validated copying and thumbnail generation.

Completed results are recorded in versioned manifests and imported into SQLite.

SQLite access uses EF Core with explicit mappings and migrations. All production schema upgrades go through `DatabaseUpgradeService`, with compatibility inspection, verified online backups, permanent upgrade records/audits, and refusal after an unresolved interruption. See [installation and data recovery](installation-and-data.md). Re-imports update processing facts while preserving provenance, manual corrections, and operation history. The manifest is the external handoff contract, not the database schema.

## Domain model

Use the [Core domain source](../src/PhotoArchive.Core/Domain) and explicit EF mappings as the authority for fields/enums rather than copying property lists into agent instructions.

- `ArchiveFile`: original/current identity and paths, hash, classification, processing/review state.
- `PhotoMetadata`: source date evidence, inferred date/confidence, camera/dimensions/GPS and media/thumbnail facts.
- `DuplicateGroup`: exact hash group and canonical file.
- `Tag` / `PhotoTag`: person/place/event/custom labels and file links.
- `ManualCorrection`: old/new values, reason, and date-change provenance.
- `OperationLog`: file/database/export actions, outcomes/errors, and recovery evidence.

## Review and exports

Home queries SQLite for filtered/sorted/paged results; related-photo heuristics only aid review. Edit handles metadata/tags, duplicate decisions, date corrections and resequencing, full-resolution inspection, video playback, and reversible delete/restore through viewmodels/services. Runtime language changes preserve archive and unsaved state.

Metadata edits update the database first. Explicit export defaults to XMP sidecars. Edit additionally offers separately confirmed embedding into managed JPEG copies with verified backups, staging, atomic publication, audit records, and interrupted-write recovery. No embedding option is exposed in setup or the CLI. See [metadata policy](metadata-policy.md) for the complete safety contract.
