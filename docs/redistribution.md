# Redistribution and signing readiness

## Collected materials

Production publishing copies legal material into `licenses/` before inventory/hash generation. `licenses/inventory.json` records exact versions, license expressions, available source revisions, copied legal filenames and SHA-256. NuGet metadata is retained beside each package's legal files. The collection includes the bundled .NET runtime, content-only LibVLC package, Rust standard library, and a conservative resolved Cargo closure (including build dependencies). ExifTool and the complete Strawberry Perl license ZIP remain beside `tools/exiftool`. No production build downloads arbitrary license text: missing upstream texts are checked into `eng/licenses/upstream/` with exact source URLs/revisions/hashes and byte-preserving Git attributes.

The bundled ExifTool/Perl distribution has a documented [UTF-8 process-manifest modification](exiftool-windows-compatibility.md) for Unicode installation paths. Original/updated manifests, original/packaged binary hashes and transformation sources accompany it. Include that modification and the original pinned distribution in the Perl redistribution/source review.

The current inventory has 45 NuGet packages and 62 Cargo packages. Available native notices from ImageMagick/Magick.NET, SkiaSharp/HarfBuzz and ANGLE are included unmodified. License expressions and notice collection are useful evidence; source/relinking obligations still need component-specific review. Missing legal files, changed pinned text, unsafe paths and existing license output are refused.

## Remaining release gate

`LicenseCollectionComplete=true` records successful collection. `RedistributionReviewComplete=false` records the unresolved native review below. Both propagate to production/installer manifests. Official distribution preparation refuses an incomplete review; explicit test preparation is marked test-only and cannot be uploaded by the draft script. Do not change the review flag merely to enable publication.

| Component | Established evidence | Work before public release |
| --- | --- | --- |
| LibVLC native `VideoLAN.LibVLC.Windows/3.0.23.1` | NuGet declares LGPL-2.1-or-later. Native exports report VLC 3.0.23, GCC 6.4.0, changeset `3.0.23-2-0-g79128878dd`; full source commit is `79128878ddb2c280bbb6c89c76a46b31a80ade1c`. Exact-commit COPYING.LIB text is pinned. | Match the packaging/build recipe and contributed native components to this LGPL package, record module licenses and provide the applicable corresponding-source/build materials or verified delivery links. The upstream packaging site currently returns an anti-bot page to automated raw/API reads. |
| LibVLCSharp 3.10.0 | LGPL text from package source commit `59d70e96026229e7c232ce5074ecefbf6f8959b6` is pinned. | Retain corresponding source at that commit and document replacing/relinking this separate assembly together with the native library. |
| Velopack SDK/CLI 1.2.161 | MIT source/license pinned to `92d6a1c91716729d449034df5c50307dcce39493`. | Review the native setup/updater's transitive components and notices against the actual tool build; the managed SDK's MIT text alone is insufficient inventory of native dependencies. |
| Native image codecs and static CRT | Vendor notice bundles and Rust standard-library copyright material are collected. Rust PE imports prove its external VC runtime dependency was removed. | Check corresponding-source/replacement materials for any copyleft native codec components and the toolchain's static runtime redistribution terms. Preserve required materials; do not strip libraries by guesswork. |

Use the [exact VLC source commit](https://github.com/videolan/vlc/commit/79128878ddb2c280bbb6c89c76a46b31a80ade1c), [LibVLCSharp source](https://code.videolan.org/videolan/LibVLCSharp/-/tree/59d70e96026229e7c232ce5074ecefbf6f8959b6), and [LibVLC NuGet packaging repository](https://code.videolan.org/videolan/libvlc-nuget) as provenance starting points. The upstream [redistribution FAQ](https://docs.videolan.me/vlc-user/en/support/faq/legalconcerns.html) explicitly calls out module licenses and source delivery. A generic VLC release source archive is not evidence that contributed-library build inputs match the shipped NuGet binaries.

Retain the completed component/source mapping with artifact hashes under `reports/verification/history/`. Put redistribution materials needed by recipients in the installed license directory or the same GitHub release assets, including a durable source-delivery index. Record actual completed review evidence before implementing an affirmative review flag. No paid file host is needed for additional public GitHub release assets.

## Unsigned beta

The user selected publisher `PhotoArchive` and an unsigned first beta. No paid signing service, certificate or signing credential is configured. Installer metadata/Windows uninstall publisher is `PhotoArchive`; Windows signature trust remains unsigned and may show an unknown-publisher/reputation prompt. Release notes state that limitation. Package hashes establish file identity and must not be presented as a trusted publisher signature.

Verify the final setup/app with `Get-AuthenticodeSignature` and record their hashes/status. Expected Velopack warnings about unsigned files are distinct from compiler/analyzer warnings (which remain errors). A later signing task must select the actual publisher identity and service/certificate first, keep signing secrets out of the repo/app, sign inner binaries before final package hashes, sign/timestamp the installer in packaging order, and verify the actual downloaded artifact. Do not promise immediate SmartScreen reputation from signing.

## Verification

Run `scripts/tests/license-contract-tests.ps1`, `scripts/tests/distribution-contract-tests.ps1`, production publish/package smoke and installer inventory checks. Compare every recorded legal-file hash with its copied bytes. Preserve legal text byte-for-byte; never substitute a package's short SPDX expression for required notices. Clean Windows and real public delivery remain separate gates in the [release plan](release-plan.md).
