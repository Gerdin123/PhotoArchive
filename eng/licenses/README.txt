PhotoArchive third-party materials

This directory records the exact resolved package versions and copies available
upstream license/copyright/notice files without changing their text. NuGet
metadata preserves authors/copyright/source revision. The conservative Cargo
closure includes build-time packages in addition to linked code. A license
expression alone does not establish redistribution completeness.

ExifTool 13.66 and its Strawberry Perl license archive remain beside the bundled
ExifTool distribution under tools/exiftool. Rust standard library copyright
material is copied from the exact compiler toolchain used for the build.

LibVLC and LibVLCSharp are separate, dynamically loaded LGPL components. Their
license texts are included. Corresponding source/build materials, native module
licenses and replacement instructions must be reviewed before public release.
Likewise review native dependencies of the installer/updater and codecs; their
wrapper package's top-level license is not an exhaustive native-library audit.

inventory.json marks outstanding redistribution reviews explicitly. Collection
of these notices is not a claim that those reviews have passed. See the release
plan and redistribution documentation for the release gate and source delivery.
