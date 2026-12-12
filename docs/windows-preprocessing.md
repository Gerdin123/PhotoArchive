# Windows preprocessing

The desktop setup and PhotoArchive.Cli use the same C# engine. Start copying validates the output plan, writes the pre-copy manifest, copies and verifies the files, generates thumbnails and saves the completed manifest.

Use `PhotoArchive.Cli.exe --help` for the supported options. A run without `--execute` writes a preview. Pass its path with `--approved-plan` to validate it before execution. Use `--db` with `--execute` to retain a review database.

## Self-contained package verification

Publish the Windows x64 Production profile and run `scripts/verify-windows-package.ps1 -PackagePath <published-folder>`. The smoke test exercises preview, approved-plan execution, HEIF thumbnail generation, original and copied hashes, and database creation. See [production release](production-release.md) for bundling and installer verification.
