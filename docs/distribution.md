# GitHub release distribution

Public installers and update files use [Gerdin123/PhotoArchive Releases](https://github.com/Gerdin123/PhotoArchive/releases). No separate hosting subscription, Docker image or server is needed. The installed client uses public URLs without a token. Publisher credentials remain in the publisher's GitHub CLI login/environment, never in the app, notes, manifests or generated scripts.

## Channels and retained artifacts

| Version | Tag | Velopack channel | GitHub release |
| --- | --- | --- | --- |
| `1.0.0-beta.1`, `1.0.0-beta.2` | `v` plus exact version | `win-x64-beta` | Prerelease |
| `1.0.0`, later stable versions | `v` plus exact version | `win-x64-stable` | Stable |

The SDK derives the update channel from the installed package; do not override it with a different default in the client. Beta clients consider prereleases, stable clients exclude them, and both require the matching channel feed. Installing the stable setup is the initial explicit way to graduate from beta. Do not silently rename channels or assume beta clients discover a stable-only feed.

Keep the full `.nupkg`, matching `releases.<channel>.json`, installer, hashes/manifests, notes and source commit for every published version. Full updates are used initially (`--delta None`); no earlier package is needed to reconstruct a delta. Never replace published assets under an existing version/tag. Fix a bad release with a higher version after checking database compatibility; keep older artifacts for diagnosis/recovery, not automatic schema downgrade. The pinned GitHub source queries ten recent releases; retain an appropriate feed among those releases and verify old-channel clients when publishing many releases on another channel.

## Prepare locally

1. Complete license/redistribution and clean Windows checks in REL-07/REL-08. Update `eng/Version.props`, Cargo package/lock versions and the release notes together. Keep numeric assembly/file versions consistent. Commit tested source first; an official build refuses dirty source.
2. Publish the production folder using [production commands](production-release.md), then package it using [installer commands](installer-updates.md). Use a new output directory for each candidate; preserve prior artifact identities.
3. Run `./scripts/prepare-github-release.ps1 -InstallerPath artifacts/releases/1.0.0-beta.1/setup -NotesPath eng/release-notes/1.0.0-beta.1.md`. This validates installer identity, all inventory hashes, feed version/channel, full-package size/SHA-1/SHA-256 and safe filenames. It creates a new `distribution` folder containing the friendly setup, full package, feed, original installer manifest, notes, `SHA256SUMS.txt` and distribution manifest. It performs no network writes.
4. Inspect the concrete files and notes. `-AllowDirty` prepares an explicitly test-only bundle for local verification; the upload script refuses it. Final notes must replace their draft status with the actual retained release-gate results.

## Explicit publication

The GitHub connector currently has no release-management operations, so publication uses GitHub CLI. Sign in locally with `gh auth login` when ready; never paste credentials into chat or put them in the source tree. Ensure the tested source commit exists in the configured remote repository before creating its tag/release. Pushing commits is a separate deliberate action.

Preview `./scripts/create-github-release.ps1 -DistributionPath artifacts/releases/1.0.0-beta.1/distribution -WhatIf`. After publication authorization, invoke the same command without `-WhatIf`. It verifies distribution hashes/provenance, creates a **draft** `v1.0.0-beta.1` release at the exact source SHA and uploads all selected assets. Beta releases are marked prerelease and are not marked latest. Existing releases/assets are never merged or overwritten. A failed upload may leave a draft: inspect it before retrying instead of deleting evidence or guessing that nothing changed.

Review the draft's notes, assets, prerelease flag, exact source/tag and download names. Publishing is the separate command `gh release edit v1.0.0-beta.1 --repo Gerdin123/PhotoArchive --draft=false`. For a qualified stable release, also deliberately set `--latest` after its validation; do not label a beta latest.

## Verify the published path

Use a disposable Windows account/machine without publisher credentials. Download the installer from its public release page, compare SHA-256 with the published sums, and install it. Publish the next higher beta with the same beta channel/full package/feed, then use the installed app's check/download actions. Confirm the offered version, cancellation/offline behavior, active-work defer, explicit restart, resulting installed version and preserved archive/settings/database hashes. Record downloaded hashes, source commits and environment under `reports/verification/history/`; do not treat a local-file feed test as proof of this network path.

On 2026-12-07 the public repository had no published releases and local GitHub CLI had no login. REL-06 local preparation/contract checks pass; live discovery/download remains pending an authorized public beta and next-beta release. No draft, tag, upload, push or publication was created during preparation.

References checked 2026-12-07: [Velopack channels](https://docs.velopack.io/packaging/channels), [public GitHub update sources](https://docs.velopack.io/integrating/update-sources), [GitHub draft creation](https://cli.github.com/manual/gh_release_create). The pinned SDK source was also inspected for release enumeration/channel selection; recheck it when upgrading the SDK.
