# Windows GUI regression tests

Run the GUI suite on Windows with .NET 10:

```powershell
dotnet test tests/PhotoArchive.Gui.Tests/PhotoArchive.Gui.Tests.csproj -m:1
```

Avalonia renders the actual XAML through Skia on a headless UI dispatcher. Captures use fixed logical sizes, English, invariant numeric formatting, local-clock fixture dates, non-hiding scrollbars, generated images, and synthetic archive paths. No personal photo collection or saved user settings are used. Windows fonts and the pinned Avalonia/Skia versions determine rendering; review baseline changes after platform or rendering dependency upgrades.

Committed PNGs under `tests/PhotoArchive.Gui.Tests/Snapshots` cover directory selection, dry-run approval, preprocessing and thumbnail progress, the completion summary, Home filters/cards at two widths, Edit at two widths, English/Swedish About, and video poster/playing states. Video screenshots use a controlled frame source so decoder timing does not affect pixels. Separate native Windows tests play the generated MP4/AVI fixtures with LibVLC and exercise audio, pause, seek, replay, and disposal.

The comparison allows channel differences up to 12 and at most 0.05% changed pixels for minor rasterization/caret differences. Missing images, size changes, and larger differences fail. A comparator test verifies that changed content is detected. Failed actual captures are saved under the ignored `obj/screenshot-failures` directory.

Interaction tests execute bound commands through keyboard input: setup approve/decline/cancel, Home filtering and selection, Edit review actions and panel restoration, language switching, and video errors/retry. These complement screenshot comparisons; pixels alone do not prove that commands work.

To intentionally update snapshots:

```powershell
$env:PHOTOARCHIVE_UPDATE_SCREENSHOTS = '1'
try {
    dotnet test tests/PhotoArchive.Gui.Tests/PhotoArchive.Gui.Tests.csproj -m:1 --filter 'FullyQualifiedName~ScreenshotRegressionTests'
} finally {
    Remove-Item Env:PHOTOARCHIVE_UPDATE_SCREENSHOTS
}
```

Inspect every changed image for layout and private paths before committing. Then run the suite again without the update flag to verify comparisons against the reviewed baselines. Never regenerate snapshots merely to silence an unexplained failure.
