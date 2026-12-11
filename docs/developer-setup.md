# Developer setup on Windows x64

Use this guide to build and run PhotoArchive from a source checkout. Start in PowerShell in the folder containing `PhotoArchive.slnx`.

## 1. Check and install the .NET SDK

```powershell
dotnet --list-sdks
dotnet --version
```

`--list-sdks` shows installed SDKs. `--version` shows the SDK selected for this checkout. [global.json](../global.json) currently requires **exactly 10.0.401** with roll-forward disabled. If the required version is missing, install that version alongside your other SDKs. A newer SDK installed by a Visual Studio update may still leave the required version missing.

Open [Microsoft's .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), find **SDK 10.0.401**, and select the **Windows x64 installer**. If the version in `global.json` changes after pulling updates, install the newly pinned SDK the same way. Open a new PowerShell window and rerun both checks from the repository root.

If PowerShell picks up a different installation, use `Get-Command dotnet -All` to see which executable comes first on `PATH`. Compare its SDK list with the x64 installation using `& "$env:ProgramFiles\dotnet\dotnet.exe" --list-sdks`. See [Microsoft's SDK detection guide](https://learn.microsoft.com/en-us/dotnet/core/install/how-to-detect-installed-versions).

## 2. Build and start PhotoArchive

```powershell
dotnet build PhotoArchive.slnx -m:1
dotnet run --project src/PhotoArchive.App/PhotoArchive.App.csproj --no-build
```

The build restores the NuGet dependencies, including Avalonia and the packaged Windows media libraries. PowerShell and the SDK are sufficient for this build. To work in Visual Studio, update **Visual Studio 2026** using **Visual Studio Installer**, select **.NET desktop development** under **Modify**, then open `PhotoArchive.slnx` and set `PhotoArchive.App` as the startup project. Check the [SDK and Visual Studio compatibility table](https://learn.microsoft.com/en-us/dotnet/core/porting/versioning-sdk-msbuild-vs) if the IDE reports an SDK mismatch.

For a first preprocessing run, select **C# in-process (parallel)** and use copies of a few sample photos in a disposable input folder. Choose separate output and database paths, then review the dry run before approving it.

## 3. Add ExifTool for metadata

Install ExifTool when you want EXIF/XMP extraction and metadata export. Without it, the app can start and date inference can use filename and filesystem evidence.

1. Download the Windows x64 ZIP listed in [eng/external-tools.json](../eng/external-tools.json) (currently **13.66**). Use `Get-FileHash -Algorithm SHA256 <zip-path>` to compare its checksum with the pinned value.
2. Extract the ZIP to a directory you can keep. Rename `exiftool(-k).exe` to `exiftool.exe` and keep the `exiftool_files` directory beside it.
3. Add the directory containing `exiftool.exe` to your user `Path` in Windows Environment Variables. Reopen PowerShell and Visual Studio so they inherit the updated path. See the [ExifTool installation instructions](https://exiftool.org/install.html).
4. Run `Get-Command exiftool -All` to see which executable is selected, then run `exiftool -ver` to check its version.

To update ExifTool when the repository pin changes, extract the new ZIP to a fresh directory, point your user `Path` at that directory, and repeat the checks. For the release package's bundled tool and Unicode-path handling, see [Production build](production-release.md) and [ExifTool Windows compatibility](exiftool-windows-compatibility.md).

## 4. Add Rust if you need the Rust preprocessor

In **Visual Studio Installer**, add **Desktop development with C++** with the MSVC x64/x86 build tools and a Windows SDK. Install the stable Windows x64 MSVC toolchain with [rustup](https://www.rust-lang.org/tools/install). If rustup is already installed, update the toolchain with `rustup update stable-x86_64-pc-windows-msvc`.

In a new PowerShell window at the repository root, verify and build the toolchain target:

```powershell
rustup show
rustc +stable-x86_64-pc-windows-msvc --version
cargo +stable-x86_64-pc-windows-msvc --version
cargo +stable-x86_64-pc-windows-msvc build --release --locked --target x86_64-pc-windows-msvc --manifest-path src/PhotoArchive.Preprocessor/Cargo.toml
```

If the linker is missing, check the C++ workload and Windows SDK in Visual Studio Installer. Restart PhotoArchive after building so it can discover the Rust CLI in the repository's Cargo output. See [Rust preprocessing](rust-preprocessing.md) for running the preprocessor directly and [Verification](verification.md) for choosing tests.
