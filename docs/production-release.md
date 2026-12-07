# Production build

REL-01/REL-02 establish a Windows x64 production folder with bundled runtime dependencies. Installer/update integration remains in the [release plan](release-plan.md). A successful folder build does not imply a public release or clean-machine certification.

## Build

Use Windows x64, PowerShell 7, .NET SDK 10.0.401, the MSVC Rust toolchain/build tools, and network access for restore/advisories. `global.json` selects the exact SDK; `.config/dotnet-tools.json` pins Velopack CLI 1.2.161. The tool's runtime may roll forward to an installed supported .NET runtime; its package version does not float.

From a clean source checkout:

```powershell
./scripts/publish-windows-release.ps1
```

The default output is `artifacts/releases/1.0.0-beta.1/win-x64`. The script refuses an existing output, output outside `artifacts/releases/`, junctions/symlinks in the destination ancestry, and uncommitted source changes. It never removes or replaces a prior artifact. For testing uncommitted implementation explicitly:

```powershell
./scripts/publish-windows-release.ps1 -AllowDirty -OutputDirectory artifacts/releases/test-candidate/win-x64
```

REL-02 adds pinned ExifTool 13.66 Windows x64 bundling, with SHA-256 from the upstream checksum file. If SourceForge serves a landing page instead of the ZIP to an automated request, download the official ZIP and supply `-ExifToolArchivePath <downloaded-file>`. This override changes only the input location: the upstream checksum is still mandatory. The complete support-file distribution is retained beside the renamed executable; no global installation or PATH change is performed.

The enhanced package check runs from an unrelated directory with PATH restricted to Windows System32. It probes bundled ExifTool, native images/SQLite/LibVLC and MP4/AVI decoding/audio tracks. It also executes the in-process C# preview/approval/import flow on generated JPEGs and verifies sidecar/embedded metadata export, original preservation, backup hashes, audit/correction records, and unchanged decoded pixels. This verifies package-local dependencies on this machine; fresh-machine certification remains REL-08. The real checksum-matching distribution passed these checks on 2026-12-07.

An incomplete/failed candidate is retained for diagnosis and has no successful release manifest. Remove obsolete candidates after reviewing their logs; preserve useful evidence under [reports](../reports/README.md).

## Version and artifact contract

`eng/Version.props` defines .NET release, assembly, and file versions. Keep the Cargo package version in sync; the script rejects a mismatch. A release bump changes those explicit files together, including Cargo's generated root-package lock entry. The current version is `1.0.0-beta.1`, with numeric assembly/file version `1.0.0.0`.

C# preprocessing defaults to the running Core assembly's release identity, excluding appended source-commit metadata; explicit legacy manifest versions remain supported. Rust uses its Cargo package version. Package smoke checks compare both engines' written manifest versions with the release identity. Installer/update packaging must consume the same release version rather than inventing another counter.

Production publishing cleans only the Rust root package's Windows Release artifacts before rebuilding, preserving dependency caches. A beta.1/beta.2 fixture exposed a stale shared executable when returning to an older Cargo version fingerprint. Do not equate Cargo's successful/fresh message with the output binary's release identity; retain the manifest-version smoke check. For manual builds after switching versions, run `cargo clean --release --target x86_64-pc-windows-msvc --manifest-path src/PhotoArchive.Preprocessor/Cargo.toml -p photoarchive-preprocessor` before rebuilding.

`Production.pubxml` selects Release, Windows x64, self-contained .NET, and the retained external preprocessors, without single-file extraction, trimming, or AOT. Symbol settings are passed consistently into both C# publishes. The publish plan excludes debug symbols and the explicitly unrelated VLC x86/ARM64 directories; every x64 VLC plugin is retained.

After published-assembly and packaged Rust/C# smoke checks pass, `release-manifest.json` records:

- Release and assembly versions, full source commit, and whether source changes were present.
- Product and publisher from shared assembly metadata; published assembly resources must match them.
- Stable package ID `PhotoArchive.Desktop` and unchanged user-data directory name `PhotoArchive`; user databases/settings/audits must not enter the production payload.
- Target/configuration, self-contained mode, SDK/compiler and pinned packaging-tool versions, and build timestamp.
- Relative path, byte length, and SHA-256 for each production file, in stable order. The manifest excludes itself from this inventory.
- Smoke-check status and any remaining dependency-packaging limitations.
- License collection and redistribution-review status; [required legal materials](redistribution.md) are included before computing the inventory.

Do not distribute a candidate with `SourceDirty=true` as an official release. Use the manifest's limitations instead of assuming tools found on the development machine are bundled. Clean-machine installation and upgrade validation remain REL-08.

## Checks

```powershell
./scripts/tests/release-contract-tests.ps1
```

These tests use disposable fixtures to exercise version/path rejection, overwrite refusal, artifact hashing/change detection, and development-file exclusion. Core tests cover default release identity and explicit legacy versions; integration/golden tests cover serialized manifests. Follow [verification](verification.md) for .NET/Rust, advisory, and native-media checks. The production script runs [package smoke checks](rust-preprocessing.md#self-contained-package-verification) with an expected release version before emitting its artifact manifest.

The app's [identity and desktop-launch contract](product-identity.md) keeps the Windows GUI subsystem, icon, About metadata, and redirected binary worker modes consistent. The installer task must reuse these assets and verify installed shortcuts/uninstall identity.
