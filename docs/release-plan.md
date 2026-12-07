# Windows 1.0 release plan

Recorded: 2026-12-06. Updated: 2026-12-07. Status: REL-01 through REL-04 complete; REL-05 is next; subsequent tasks are open. This is the next-work backlog requested after the workflow and temporary-file cleanup. Production-folder checks are not evidence that an end-user installer or updater is finished.

Keep task status and release-specific choices here. The [checkpoint](handoff-next-session.md) points to the next task; [approved decisions](approved-decisions.md) records established product behavior; [reports](../reports/README.md) holds verification evidence. Do not copy this backlog into `AGENTS.md` or append competing task lists elsewhere.

## Goal and constraints

Deliver an easy-to-install Windows desktop application with an original icon, clear version information, safe updates, and preserved user archives. The user downloads one setup `.exe`; the installed application may contain the native libraries and helper executables it needs.

- Start with Windows x64, self-contained .NET publishing, the existing Rust/C# engines, and required native dependencies. Users must not need the .NET SDK, Rust toolchain, developer tools, or a separately configured ExifTool installation.
- Keep photo management local and functional offline. Network access is for optional update checks/downloads, not archive hosting.
- Do not require the user to operate or pay for a hosting server. Public GitHub Releases is the proposed download/update location, subject to confirming public distribution is acceptable.
- Use one agent and sequential work. Docker is not part of this desktop distribution plan. Package the application before considering size optimizations; do not enable aggressive trimming/AOT or force a single installed executable without compatibility evidence.

## Delivery choices

On 2026-12-07 the user selected public GitHub downloads, publisher name `PhotoArchive`, and an unsigned first beta. Use the open-source Velopack tooling for setup/updates and GitHub Releases for the public feed. Implementation is authorized task by task; publication is still a separate release action. Final icon design and any later trusted-signing route remain future choices. No paid Velopack hosting service is required.

If the requirement means no online file storage anywhere, use manually shared installers instead; automatic discovery/download of new versions requires a reachable release location. Trusted code signing is a separate possible expense from file hosting. Do not promise that signing will immediately remove Windows reputation warnings.

## Ordered tasks

### REL-01 — Repeatable production build

- [x] Define a versioned Windows x64 Release publish profile/script and pinned packaging-tool version. Bundle the .NET runtime and retained preprocessors; exclude tests, development tools, and unnecessary build artifacts. Preserve required native plugins and notices rather than deleting DLLs by guesswork.
- [x] Establish app/assembly/installer/update version consistency, starting with `1.0.0-beta.1`. Record the source commit and artifact hashes. Build on Windows; use the existing [publish and smoke checks](rust-preprocessing.md#self-contained-package-verification) as the starting point.

Done when the same documented process produces a complete production folder without dependencies on scratch directories or the developer's installed tools.

Completed 2026-12-07: [production build instructions](production-release.md), SDK/tool pins, shared version checks, guarded output paths, packaged Rust/C# version/hash smoke checks, and a 675-file x64 runtime inventory. [Verification evidence](../reports/verification/history/2026-12-07/rel-01/summary.json) records 507 .NET tests, 17 Rust tests, warning-free linting, and clean advisory checks after updating serde_json to 1.0.157. External-tool bundling and clean-machine certification remain REL-02/REL-08; no installer or public release is implied by this completion.

### REL-02 — Complete dependency packaging

- [x] Bundle ExifTool and its required support files; replace implicit reliance on `PATH` with explicit installed-tool resolution, preserving deliberate configuration overrides where supported.
- [x] Verify image decoding, HEIC/HEIF, SQLite, LibVLC audio/video, Rust, both C# engines, and native runtime loading from the production package. Keep helper processes hidden and their paths independent of the working directory.

Done when the production folder can preprocess, inspect media, and perform explicit metadata export from an unrelated working directory with a System32-only PATH. Clean-machine prerequisites, installation, and upgrade certification are the later REL-08 gate; this task verifies payload completeness on the build machine.

Completed 2026-12-07: the user-supplied official ExifTool 13.66 x64 ZIP matched the pinned upstream checksum. The complete support distribution, explicit bundled paths, hidden/config-isolated children, and guarded extraction pass verification. A 1,188-file production candidate passed Rust/C# CLI and in-process preprocessing, HEIF/native decoding, SQLite, MP4/AVI playback/audio-track checks, and sidecar/embedded export with original/pixel/backup/audit checks under System32-only PATH. [Final evidence](../reports/verification/history/2026-12-07/rel-02/summary.json) supersedes the earlier [prepared-code boundary](../reports/verification/history/2026-12-07/rel-02-prepared/summary.json). No clean-machine or installer claim is implied.

### REL-03 — Product identity and desktop launch

- [x] Create an original icon master and multi-resolution Windows `.ico`; apply it to the application and windows. Provide the same asset for installer, shortcut, and uninstall wiring in REL-05.
- [x] Add consistent product/publisher/version metadata and a localized About view. Make ordinary app launch a GUI experience without a console window; preserve decoder-worker arguments and redirected binary/stdout protocols.

Done when the executable/window and About share the original icon and release identity, the executable uses the Windows GUI subsystem, and hidden helper modes still pass their tests. Start menu, installer and uninstall surfaces are verified after REL-05 creates them.

Completed 2026-12-07: [identity contract and icon regeneration](product-identity.md), original SVG/PNG/nine-size ICO, Windows GUI executable metadata, and a localized modal About view that preserves unsaved edits. Reviewed English/Swedish screenshots, all 523 .NET tests, release guards, and the production package's redirected worker/runtime/workflow checks passed. [Evidence](../reports/verification/history/2026-12-07/rel-03/summary.json) records the package and remaining installer-surface boundary.

### REL-04 — Installation and user-data boundaries

- [x] Choose a stable installer identity and installation folder separate from the existing `%LocalAppData%\PhotoArchive` settings/log directory and user-selected databases/media. Check Velopack's replaceable installation layout before choosing its package ID.
- [x] Define upgrade/uninstall retention, SQLite backup-before-migration, interrupted-upgrade recovery, and incompatible-version handling. A binary rollback must not be assumed to undo a database migration. Preserve existing settings and archive paths.

Done when the stable identity/storage boundaries and database upgrade/recovery guards pass fixture tests. Installer/update code in REL-05 must obey the retention contract; actual install/update/uninstall preservation is certified in REL-08.

Completed 2026-12-07: [installation and recovery contract](installation-and-data.md), stable `PhotoArchive.Desktop` program identity separate from unchanged `PhotoArchive` data paths, program-directory/junction guards, and production-payload user-data refusal. All production migration paths use verified online SQLite backups, permanent upgrade records/audits, schema compatibility checks, and explicit recovery to a new path. [Verification](../reports/verification/history/2026-12-07/rel-04/summary.json) covers 562 .NET tests across projects, including WAL, disk space, lock, audit/failure/interruption, incompatible schema, and recovery cases, plus complete packaged smoke. No installer/uninstaller has yet been run.

### REL-05 — Installer and updater integration

- [x] Package `PhotoArchive-Setup.exe` with Velopack, shortcuts, uninstall support, and a documented install scope. Integrate its lifecycle without breaking app startup or decoder-helper execution.
- [x] Add localized update state/actions behind application services/viewmodels: check, download, confirm, apply/restart. Keep offline operation available and defer replacement/restart during preprocessing, metadata writes, transfers, or other active archive operations. Handle failed/interrupted downloads and updates without damaging the installed app or user data.

Done when setup and an installed-version update work from production artifacts, with meaningful lifecycle and failure-path coverage.

Completed 2026-12-07: [installer/update contract and commands](installer-updates.md), pinned SDK/bootstrap, user-confirmed English/Swedish updates, cross-process C#/Rust activity leases, and static Rust CRT. All 591 .NET tests, 18 Rust tests, release guards, native package checks, and dependency checks passed. A disposable per-user install updated beta.1 to beta.2, deferred active/cached startup replacement, restarted into the expected package, and uninstalled with all eight fixture files unchanged. [Evidence](../reports/verification/history/2026-12-07/rel-05/summary.json) distinguishes this build-machine test from REL-08 clean Windows validation. Nothing was published or signed.

### REL-06 — Distribution and release process

- [x] Confirm public-download acceptability and the release repository/feed. Configure GitHub Releases publication of the installer, required update packages/feed metadata, checksums, and release notes. Do not embed a private GitHub credential in the distributed application.
- [x] Separate beta and stable channels, document version/tag/publication steps, and retain prior packages needed for recovery or update generation. Start with local Windows builds; add CI only when useful and its usage/cost is understood.

Done when an installed beta discovers and downloads the next intended beta from the chosen feed. Publishing remains an explicit release action, not an automatic consequence of development or tests.

Local preparation implemented 2026-12-07: [distribution process](distribution.md), guarded bundle/checksums/notes preparation, clean-source upload refusal and draft-only GitHub CLI creation. Beta/stable and corruption/path/overwrite tests pass, including a real hashed REL-05 installer bundle. Public repository confirmed; no releases exist and CLI is not authenticated. **REL-06 acceptance remains pending** live installed-beta discovery/download after authorized publication. Continue independent redistribution and clean-machine readiness work before requesting that release action.

### REL-07 — Signing and redistribution readiness

- [ ] Inventory bundled dependencies and include their required licenses/notices and redistribution materials. Confirm a signing route, publisher identity, and budget before broad distribution.
- [ ] If signing is configured, sign/timestamp the appropriate executables and installer in the correct packaging order, verify signatures, and test the actual downloaded artifact. Clearly document unsigned-beta limitations if that is the chosen initial route.

Done when the release's dependency notices and signing/distribution limitations are documented and verified without claiming guaranteed immediate SmartScreen trust.

In progress 2026-12-07: [redistribution/signing contract](redistribution.md), exact upstream license pins, automated byte-preserving legal-material collection, 45 NuGet/62 Cargo entries, and explicit unsigned-beta metadata/checks. A fresh setup containing notices and an installed beta.1→beta.2→uninstall roundtrip passed. Native LibVLC/contribution build sources, native updater transitive notices and codec/static-runtime review remain open; official distribution creation refuses the incomplete review. **REL-07 is not complete** merely because top-level package license text was collected.

### REL-08 — Clean-machine installation and upgrade validation

- [ ] Test without the developer's SDK, Rust, ExifTool, or tool-specific `PATH`. Cover first install, ordinary-user launch, original-safe preprocessing, image/video inspection, metadata export, localization, and offline use.
- [ ] Test `beta.1` to `beta.2`, restart/defer behavior, interrupted updates, database backup/recovery, reinstall, and uninstall. Verify archive/settings integrity before and after each operation using disposable fixture copies.
- [ ] Run affected tests, package checks and dependency advisories under [verification guidance](verification.md); retain source commit, environment, commands, results, hashes, and material limitations under `reports/`.

Done when clean-machine installation, updating, and uninstall pass without deleting user data or relying on development-machine state.

Preparation implemented 2026-12-07: [portable clean Windows kit](clean-windows-testing.md), a Windows PowerShell 5.1 runner, increasing-version/hash/path/environment guards, corrupt-download/defer/restart/native workflow/reinstall/uninstall coverage and two manual GUI checkpoints. Build-machine ASCII and Japanese-path rehearsals pass; the latter exposed and verified fixes for [Unicode runtime/worker paths](exiftool-windows-compatibility.md). [Preparation evidence](../reports/verification/history/2026-12-07/rel-08-prepared/summary.json) explicitly leaves clean environment, manual GUI, forced interruption and public delivery unverified. The user has another Windows computer available; the transferable kit is ready for that environment. **REL-08 acceptance remains pending**, and REL-09 publication/delivery has not begun.

### REL-09 — Beta delivery and version 1.0

- [ ] Deliver `1.0.0-beta.1` to an initial test audience, then prove a real update to `beta.2`. Collect installation/update/usability issues and resolve release blockers.
- [ ] Produce the stable `1.0.0` artifacts, release notes, download/update instructions, and support/log-location guidance after the production checks pass. Link the final evidence from the checkpoint and move only settled behavior into its owning contract documents.

Done when the tested installer and update path are ready for a deliberate stable release. Do not mark the release complete merely because development builds pass.

## Reference material

- [Current Windows publish/decoder/package contract](rust-preprocessing.md)
- [Velopack installation layout and icon options](https://docs.velopack.io/packaging/installer)
- [Velopack distribution and release assets](https://docs.velopack.io/distributing/overview)
- [GitHub Releases](https://docs.github.com/en/repositories/releasing-projects-on-github/about-releases)
- [Windows signing and SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)

These external references were checked during the release discussion. Recheck applicable tooling, signing, distribution terms, and security guidance when implementing those tasks.
