# PhotoArchive

PhotoArchive is a local-first photo archive tool: deterministic preprocessing creates a reviewable archive, then an Avalonia desktop app supports manual correction and review. Originals are preserved by default, with manifests and audit records for traceability.

## Current capabilities

- Recursive classification, SHA-256 exact duplicates, metadata/date inference, deterministic output paths, dry-run approval, verified copies, and permanent manifests/logs.
- Windows Rust preprocessing plus retained in-process/external C# engines. External engines hand a versioned manifest to the app for transactional SQLite import.
- Paged SQLite gallery with search, date/year/decade, media, tag, duplicate, uncertainty, and review filters.
- Full-resolution oriented image inspection with bounded decoding, pan/zoom, fit and 1:1, including TIFF and HEIC/HEIF.
- In-app MP4/AVI playback with audio, poster, seek, replay, and failure/retry behavior. Bulk preprocessing generates deterministic posters without native video decoding.
- Date correction/resequencing, duplicate marking, tag management, reversible managed-copy deletion/restore, and related-photo review aids.
- English/Swedish runtime switching and settings backup/recovery.
- Explicit XMP sidecar export, plus separately confirmed embedded EXIF/XMP export into backed-up managed JPEG copies from Edit.
- Windows interaction/screenshot regression coverage and packaged Rust/C# smoke checks.

The [current checkpoint](docs/handoff-next-session.md) records dated verification evidence. It is not a replacement for running checks after changes.

## Repository map

| Path | Purpose |
| --- | --- |
| `src/PhotoArchive.Core` | Domain rules and contracts |
| `src/PhotoArchive.Infrastructure` | Filesystem, ExifTool, SQLite, manifests, decoding and settings |
| `src/PhotoArchive.App` | Avalonia desktop review UI |
| `src/PhotoArchive.Cli` | Retained C# CLI |
| `src/PhotoArchive.Preprocessor` | Rust CLI, built separately with Cargo |
| `tests` | Core, App, Integration and GUI .NET projects |
| `docs` | Maintained product/architecture/verification contracts |
| `reports` | Curated benchmark and verification evidence, separate from disposable build output |
| `.agents/skills/photoarchive-verify` | Repository-local verification workflow |

## Requirements and development

Use .NET 10 SDK, Avalonia desktop dependencies, and ExifTool on `PATH` for robust EXIF/XMP support. Date reading falls back to filename/filesystem evidence when ExifTool is unavailable. The app uses EF Core/SQLite locally. Windows Rust builds require the MSVC Rust toolchain/build tools; see [Rust preprocessing](docs/rust-preprocessing.md).

From the repository root:

```powershell
dotnet build PhotoArchive.slnx -m:1
dotnet test PhotoArchive.slnx -m:1 --no-build
cargo test --manifest-path src/PhotoArchive.Preprocessor/Cargo.toml --locked
```

Use [verification guidance](docs/verification.md) to select affected tests and dependency/package checks. [GUI regression instructions](docs/gui-regression-tests.md) explain Windows snapshots and baseline review; [Home performance](docs/home-performance.md) describes the 50,000-file benchmark.

## CLI and desktop use

For a versioned Windows x64 production folder with bundled .NET/runtime preprocessors and artifact hashes, follow [Production build](docs/production-release.md). Installer and external-tool completion remain separate release tasks.

Dry-run the C# CLI:

```powershell
dotnet run --project src/PhotoArchive.Cli/PhotoArchive.Cli.csproj -- --input "E:\Photos\Input" --output "E:\Photos\Output"
```

Explicitly execute and import a local review database:

```powershell
dotnet run --project src/PhotoArchive.Cli/PhotoArchive.Cli.csproj -- --input "E:\Photos\Input" --output "E:\Photos\Output" --execute --db "E:\Photos\Output\photoarchive.db"
```

In desktop setup, choose original/cleaned/database paths, review the dry-run, then approve execution. Open an existing archive directly:

```powershell
dotnet run --project src/PhotoArchive.App/PhotoArchive.App.csproj -- --db "E:\Photos\Output\photoarchive.db"
```

Explicitly export corrected dates to XMP sidecars from the CLI:

```powershell
dotnet run --project src/PhotoArchive.Cli/PhotoArchive.Cli.csproj -- --write-metadata --db "E:\Photos\Output\photoarchive.db"
```

The CLI does not offer embedded writes. Edit's managed-JPEG option has a separate confirmation and backup/recovery workflow. See [metadata policy](docs/metadata-policy.md).

For Rust commands, approved-plan execution, decoder limits and Windows publishing/smoke checks, see [Rust preprocessing](docs/rust-preprocessing.md). See [archive rules](docs/archive-rules.md) for output naming, strict calendar decades, duplicates, unsupported files and the manifest contract.

## Project guidance

Next planned work is the [Windows 1.0 release plan](docs/release-plan.md): a production build, bundled dependencies, icon, installer, safe updates, distribution, and clean-machine verification. The plan is the task backlog; the [checkpoint](docs/handoff-next-session.md) records current progress.

[AGENTS.md](AGENTS.md) contains essential agent rules and a task-to-document routing table. Use one agent by default; parallel delegation requires an explicit request for the current task. Detailed [architecture](docs/architecture.md), [UI requirements](docs/ui-guidelines.md), and [approved decisions](docs/approved-decisions.md) are loaded only when relevant.

Safety rules remain mandatory: preserve originals, plan before execution, verify copied hashes, never silently overwrite, store corrections in SQLite before explicit metadata export, and retain manifests/audits. Cloud sync, face recognition, AI auto-tagging, automatic similarity deletion, multi-user collaboration and mobile clients remain outside the approved scope.
