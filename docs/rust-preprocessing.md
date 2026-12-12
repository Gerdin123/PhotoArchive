# Windows Rust preprocessing

Setup defaults to the packaged Rust executable. Rust runs queued analysis and proceeds directly to validated copying. Interactive C# setup also proceeds directly from validated planning to copying. External engines produce the permanent manifest; the app validates and imports it transactionally. Copy failures preserve the final manifest and leave the review database unchanged.

## Image decoding and thumbnails

Rust owns thumbnail JPEG encoding, publication, average-color/perceptual-hash analysis, and manifest results. Its normal image decoder handles supported formats within a 128 MiB allocation limit. When decoding fails, including HEIC/HEIF or an image exceeding that limit, Rust can request pixels from the app's existing bounded image decoder.

The packaged app is found beside `Rust-preprocessor.exe`. Setup explicitly supplies its own executable. A standalone invocation can select another installed app:

```powershell
Rust-preprocessor.exe --input X:\Originals --output X:\Archive --image-decoder X:\PhotoArchive\PhotoArchive.App.exe
```

This example is a dry run. Execution uses the existing `--execute` and approved-plan contract. A framework-dependent `PhotoArchive.App.dll` is also supported through the .NET host; the self-contained Windows package uses its executable.

The helper does not open a window. It applies orientation/color conversion and returns at most 480×480 BGRA pixels over a versioned binary pipe. It uses the same isolated decoder as Edit: a bounded pixel cache, disk-backed decoding, Windows process-memory limit with monitored fallback, and source/cache cleanup before success. The helper has a 60-second cancellation deadline; Rust enforces a 90-second deadline, drains diagnostics concurrently, caps output, validates dimensions/lengths, and reaps the helper on failure. Setup's process job covers the external process tree during cancellation.

The protocol contains six little-endian 32-bit integers: version (1), oriented source width/height, output width/height, and byte length, followed by exactly that many BGRA bytes. Rust validates the complete frame before allocating the RGB thumbnail and flattens transparency onto white. Rust then publishes the JPEG without overwriting an existing file. Video posters remain deterministic Rust-generated images without native video decoding.

Worker JSON requests and text diagnostics explicitly use UTF-8, including raw Unicode path characters from Rust. Binary stdout retains the exact frame format above. Escaped JSON alone does not test the raw UTF-8 boundary; regression coverage exercises both encodings and checks original hashes, released handles and bounded frames. [ExifTool's Windows compatibility](exiftool-windows-compatibility.md) separately covers the vendor runtime's own installation path.

A missing decoder or corrupt image records `ThumbnailStatus=Failed` and diagnostics in the manifest; verified archive copies and originals are preserved. App import retains the thumbnail result and its audit entry. The Windows tests exercise HEIC, HEIF, a 32-megapixel HEIC, Unicode paths, orientation, corrupt input, missing helpers, malformed frames, long blocked input, noisy errors, and timeouts.

## Dates and dependency checks

`time` replaces the unmaintained `chrono` dependency following [RUSTSEC-2026-0543](https://rustsec.org/advisories/RUSTSEC-2026-0543.html). This advisory concerns maintenance; it does not identify a specific exploit. The resolved lockfile also includes current compatible patch versions of existing dependencies.

Manifest schema 1 still uses RFC 3339 strings, retains offsets and fractional precision, and accepts missing optional legacy date evidence. Date ordering compares instants. Dates without offsets use the computer's timezone: nonexistent daylight-saving times are rejected and ambiguous autumn times choose the later instant, preserving the previous policy. Tests cover positive/negative offsets, leap days, precision, null/legacy fields, both DST transitions, and ordering. The existing C#/Rust shared-fixture comparison verifies the handoff contract.

Verification on Windows:

```powershell
$env:CARGO_INCREMENTAL = '0'
cargo fmt --check --manifest-path src/PhotoArchive.Preprocessor/Cargo.toml
cargo clippy --locked --target x86_64-pc-windows-msvc --all-targets --manifest-path src/PhotoArchive.Preprocessor/Cargo.toml -- -D warnings
cargo test --locked --target x86_64-pc-windows-msvc --manifest-path src/PhotoArchive.Preprocessor/Cargo.toml
cargo build --release --locked --manifest-path src/PhotoArchive.Preprocessor/Cargo.toml
dotnet test PhotoArchive.slnx -m:1
dotnet list PhotoArchive.slnx package --vulnerable --include-transitive
```

The December 6, 2026 advisory checks reported no NuGet findings and no OSV findings across the 67 locked Rust registry packages. Advisory checks must be refreshed when dependencies change.

## Self-contained package verification

The retained C# CLI inherits the app's self-contained setting and shares its bundled runtime. A framework-dependent CLI placed beside a self-contained host can incorrectly search the package directory for an installed shared framework; the smoke check guards against this packaging failure.

From the repository root in PowerShell 7:

```powershell
dotnet publish src/PhotoArchive.App/PhotoArchive.App.csproj -c Release -r win-x64 --self-contained true -p:IncludeRustPreprocessor=true -o obj/windows-verification/publish
./scripts/verify-windows-package.ps1
```

The script uses a copied synthetic HEIF fixture with a Unicode path, verifies Rust's preview/approval flow and adjacent-decoder discovery, checks the generated JPEG and original/copy hashes, and runs the packaged C# CLI through SQLite import. It removes successful scratch runs under ignored `obj/windows-verification`; failed runs remain for diagnosis. An alternate self-contained package directory can be supplied with `-PackagePath`. The [production publisher](production-release.md) additionally checks the bundled dependencies, in-process C# workflow, metadata export, and native playback with System32-only PATH.
