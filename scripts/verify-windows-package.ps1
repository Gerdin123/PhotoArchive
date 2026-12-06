param([string]$PackagePath)

$ErrorActionPreference = 'Stop'
$env:LC_ALL='C'; $env:LC_CTYPE='C'; $env:LANG='C'
$repository = Split-Path -Parent $PSScriptRoot
$package = if ($PackagePath) { (Resolve-Path -LiteralPath $PackagePath).Path } else { Join-Path $repository 'obj/windows-verification/publish' }
foreach ($required in @('PhotoArchive.App.exe', 'Rust-preprocessor.exe', 'PhotoArchive.Cli.exe', 'coreclr.dll', 'hostfxr.dll')) {
    if (-not (Test-Path (Join-Path $package $required))) { throw "Missing packaged dependency: $required" }
}
$root = Join-Path $repository ('obj/windows-verification/smoke-' + [Guid]::NewGuid().ToString('N'))
$inputPath = Join-Path $root 'original med mellanslag 日本語'
$outputPath = Join-Path $root 'rust archive'
$null = New-Item -ItemType Directory -Path $inputPath
$fixture = Join-Path $repository 'tests/PhotoArchive.IntegrationTests/Fixtures/inspection-red.heic'
$fixtureHash = (Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash
$source = Join-Path $inputPath '20070414-fixture.heif'
Copy-Item -LiteralPath $fixture -Destination $source
$preview = Join-Path $outputPath 'Manifests/preprocessing-preview.json'
$executed = Join-Path $outputPath 'Manifests/preprocessing-executed.json'
& (Join-Path $package 'Rust-preprocessor.exe') --input $inputPath --output $outputPath --manifest $preview
if ($LASTEXITCODE -ne 0) { throw 'Packaged Rust preview failed.' }
if (Test-Path (Join-Path $outputPath 'Photos')) { throw 'Preview copied files.' }
# Omit --image-decoder to verify discovery beside the packaged Rust executable.
& (Join-Path $package 'Rust-preprocessor.exe') --input $inputPath --output $outputPath --manifest $executed --execute --approved-plan $preview
if ($LASTEXITCODE -ne 0) { throw 'Packaged Rust execution failed.' }
$manifest = Get-Content -LiteralPath $executed -Raw | ConvertFrom-Json
if (-not $manifest.ExecutionCompleted -or $manifest.SchemaVersion -ne 1 -or $manifest.Files.Count -ne 1) { throw 'Invalid packaged manifest.' }
$file = $manifest.Files[0]
if ($file.ExecutionResult -ne 'Copied' -or $file.ThumbnailStatus -ne 'Generated') { throw ('Packaged HEIF thumbnail failed: ' + $file.ThumbnailError) }
if (-not (Test-Path -LiteralPath $file.ThumbnailPath)) { throw 'Packaged thumbnail is missing.' }
$thumbnail = [IO.File]::ReadAllBytes($file.ThumbnailPath)
if ($thumbnail.Length -lt 100 -or $thumbnail[0] -ne 255 -or $thumbnail[1] -ne 216) { throw 'Packaged thumbnail is not JPEG.' }
foreach ($path in @($source, $file.PlannedDestination, $fixture)) {
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $fixtureHash) { throw 'A source or copy hash changed.' }
}
$csharpOutput = Join-Path $root 'csharp archive'
$database = Join-Path $root 'csharp-review.db'
& (Join-Path $package 'PhotoArchive.Cli.exe') --input $inputPath --output $csharpOutput --execute --db $database
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $database)) { throw 'Packaged C# CLI/database smoke failed.' }
if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $fixtureHash) { throw 'C# CLI changed the source.' }
'Packaged Windows smoke passed: Rust preview/approval, HEIF decoder discovery, JPEG publication, original/copy hashes, and C# CLI SQLite import.'
