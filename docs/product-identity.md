# Product identity and desktop launch

PhotoArchive's product and publisher names come from the shared assembly metadata in `eng/Version.props`; the displayed version is `ApplicationVersion.Current`. About uses those values, the shared icon, and the English/Swedish language store. Opening/closing the dialog must not replace the current page or save/discard archive edits. Language switching updates the dialog in place.

The original icon master is `src/PhotoArchive.App/Assets/photoarchive.svg`: a teal tile with stacked photographs, a sun, and a landscape. Generated `photoarchive.png` and multi-resolution `photoarchive.ico` are committed build inputs. Regenerate on Windows with:

```powershell
dotnet run --project scripts/IconGenerator/IconGenerator.csproj -- src/PhotoArchive.App/Assets
```

The generator uses the existing pinned Magick.NET dependency and produces PNG-compressed ICO frames at 16, 20, 24, 32, 40, 48, 64, 128 and 256 pixels. Ordinary application builds do not run the generator or require scratch output. The executable's Windows resource and Avalonia windows use the same ICO; About uses the matching PNG. REL-05 must pass this ICO to installer, shortcut, and uninstall registration options and verify the installed surfaces.

The app is a Windows GUI executable (`WinExe`). Do not allocate or attach a console on ordinary launch. Hidden image-inspection and thumbnail workers continue to use redirected standard handles; their binary protocols must remain byte-exact. Production diagnostics similarly use redirected JSON output and exit codes. Verify the PE GUI subsystem, packaged Rust-to-app thumbnail bridge, native image workers, and runtime/workflow diagnostics whenever changing the launch type or startup dispatch. The retained C# and Rust CLI executables remain console applications.

An invalid/missing icon is a build or package verification failure. Invalid diagnostic arguments must return a nonzero exit code without opening a GUI. A failed About dialog must not mutate archives/settings. Installer/update lifecycle dispatch is a separate REL-05 contract.
