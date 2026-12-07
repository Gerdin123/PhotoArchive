# Verification

Choose checks from the change's observable behavior and dependency boundaries. Run sequentially. Run affected tests after code changes; add expected, negative, and edge cases for newly exposed gaps. Fix failures before handoff. No new tests are needed merely to assert documentation wording.

## Choose the affected checks

| Change | Checks |
| --- | --- |
| Docs, agent instructions, skill text only | `git diff --check`; validate changed local links and skill frontmatter; inspect for contradictory guidance. No .NET/Rust/media suite unless executable behavior changed. |
| Domain dates, naming, duplicate selection, collision rules | Core tests, affected integration tests, normalized golden output plans. Include reruns, unsupported/unknown dates and affected-day resequencing. |
| Filesystem, SQLite, manifests, metadata | Affected integration tests on fixture copies: originals/hashes, collision refusal, failure/recovery, transactions, repeat import, provenance/audit. Add Core/App checks when their contracts change. |
| Viewmodels, settings, language | App tests and relevant integration tests; GUI interactions for visible binding/language changes. Cover fallback, persistence, unsaved state, and partial/corrupt writes when affected. |
| XAML, media surfaces, native playback | Relevant GUI interaction/screenshot tests and App state tests. For LibVLC lifecycle/decoding changes run real Windows playback tests, not only controlled screenshot frames. |
| Rust, C#/Rust handoff, shared planning/schema | Rust fmt/clippy/tests, C# manifest tests and shared parity fixtures; full .NET suite if importer/shared review behavior changes. |
| Dependencies, shared build settings, release packaging | Restore/build/test affected runtimes, refresh dependency advisories, and package smoke checks when distribution changes. |

The test projects are `PhotoArchive.Core.Tests`, `PhotoArchive.App.Tests`, `PhotoArchive.IntegrationTests`, and `PhotoArchive.Gui.Tests`. GUI/native coverage needs Windows and the pinned rendering/media dependencies. Read [GUI regression tests](gui-regression-tests.md) before updating snapshots; inspect every changed image and then compare without the update flag.

Integration test classes run sequentially because SQLite fixture cleanup clears process-wide pools; parallel class cleanup can invalidate another fixture's live native handle. Explicit concurrency tests still run their own competing operations. Preserve this isolation until cleanup is scoped to individual fixture pools.

## .NET commands

Run from the repository root in PowerShell with .NET 10. For a focused change, select the project and actual test class names; do not treat a zero-test match as success:

On Windows, ExifTool's bundled Perl rejects an inherited Unix `C.UTF-8` locale. For metadata/native verification, use the same shell locale as the package verifier before invoking tests; this preserves UTF-8 argument handling and avoids locale warnings being treated as unsafe metadata writes:

```powershell
$env:LC_ALL = 'C'
$env:LC_CTYPE = 'C'
$env:LANG = 'C'
```

Focused examples:

```powershell
dotnet test tests/PhotoArchive.Core.Tests/PhotoArchive.Core.Tests.csproj -m:1
dotnet test tests/PhotoArchive.IntegrationTests/PhotoArchive.IntegrationTests.csproj -m:1 --filter 'FullyQualifiedName~ManifestImportTests|FullyQualifiedName~RustPreprocessorParityTests'
```

For cross-layer changes or release verification:

```powershell
dotnet build PhotoArchive.slnx -m:1
dotnet test PhotoArchive.slnx -m:1 --no-build
```

Only use `--no-build` after a successful matching build with unchanged inputs/configuration. Use `--no-restore` only with valid restored dependencies. Tests must have meaningful assertions for hashes, inference priority, strict decades, same-day ordering, collisions, unsupported files, dry-run manifests, reruns, correction resequencing, and metadata wrappers where those behaviors change.

Compiler/analyzer warnings are errors through `Directory.Build.props`; fix causes rather than weakening it. Review skipped or platform-dependent coverage explicitly. Never describe a skip, blocked tool, or missing fixture as a passing verification.

## Rust, packages, and performance

Use the fmt/clippy/test and Windows publish/smoke commands in [Rust preprocessing](rust-preprocessing.md). Shared manifest or planning changes require `RustPreprocessorParityTests` against the current Rust executable; rebuild it after relevant source/lockfile changes.

For NuGet dependency changes:

```powershell
dotnet restore PhotoArchive.slnx
dotnet list PhotoArchive.slnx package --vulnerable --include-transitive
```

Installer/distribution/legal-material changes also use `scripts/tests/release-contract-tests.ps1`, `scripts/tests/distribution-contract-tests.ps1` and `scripts/tests/license-contract-tests.ps1` as applicable. A new dependency needs recorded licenses/notices and native source review under [redistribution readiness](redistribution.md). Use the disposable [installed-update harness](installer-updates.md) for actual setup/restart/uninstall behavior; local-file feed checks do not certify public GitHub delivery.

For Cargo dependency changes, query a current advisory service/scanner against the resolved `Cargo.lock` packages, including transitive dependencies, and record the scanner/date. Do not introduce known vulnerable packages or suppress advisories by default. Network failure means the advisory check is incomplete, not clean. Narrow documented exceptions require a defensible reason and relevant coverage.

Run the [50,000-file Home benchmark](home-performance.md) for Home query/paging/rendering performance changes; it is not required for unrelated edits. Run [Windows package smoke checks](rust-preprocessing.md#self-contained-package-verification) for runtime/decoder/CLI packaging changes.

## Logs and completion

Keep large logs/results under ignored `reports/verification/runs/<task>/`. Curate reusable evidence according to [report retention](../reports/README.md); keep temporary binaries, databases, and copied media in disposable `obj/` scratch directories and remove them when finished. Capture the process exit code and relevant warnings, failed tests, or zero-test selections; retaining a log must not hide a failure. Return concise command/result summaries and log paths when useful.

Once relevant checks pass, repeat only those invalidated by later changes. A full-suite pass is reusable until subsequent edits affect its inputs; do not automatically run it after every small edit. Finish with a sequential diff review for scope, safety contracts, and accidental fixture/private data.

When a task needs a durable handoff, replace the [checkpoint](handoff-next-session.md) with its current state, next concrete work, blockers, and verification evidence. Record the full commit hash, date, commands/results and whether the tree had relevant uncommitted changes. A historical checkpoint is not a new verification run.
