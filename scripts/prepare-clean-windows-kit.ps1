#Requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$BeforeInstallerPath,[Parameter(Mandatory)][string]$AfterInstallerPath,[string]$OutputDirectory,[switch]$CreateZip)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$repository=Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'packaging/Release.Common.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'packaging/Distribution.psm1') -Force
$before=Test-PhotoArchiveInstaller $BeforeInstallerPath -AllowDirty
$after=Test-PhotoArchiveInstaller $AfterInstallerPath -AllowDirty
if ($before.Manifest.Channel -ne $after.Manifest.Channel -or
    [System.Management.Automation.SemanticVersion]::Parse($after.Manifest.Version) -le [System.Management.Automation.SemanticVersion]::Parse($before.Manifest.Version)) {
    throw 'The verification kit needs increasing versions on the same channel.'
}
if (-not $OutputDirectory) { $OutputDirectory='artifacts/releases/clean-windows-kit-'+[Guid]::NewGuid().ToString('N') }
$destination=Resolve-PhotoArchiveArtifactDirectory $repository $OutputDirectory
if ($CreateZip -and (Test-Path -LiteralPath ($destination+'.zip'))) { throw 'Kit ZIP already exists; choose a new output directory.' }
$null=New-Item -ItemType Directory -Path $destination
Copy-Item -LiteralPath (Join-Path $before.Root 'PhotoArchive-Setup.exe') -Destination (Join-Path $destination 'install-before.exe')
Copy-Item -LiteralPath (Join-Path $after.Root 'PhotoArchive-Setup.exe') -Destination (Join-Path $destination 'install-after.exe')
$feed=Join-Path $destination 'feed'; $null=New-Item -ItemType Directory -Path $feed
foreach ($name in @($after.PackageName,$after.FeedName)) { Copy-Item -LiteralPath (Join-Path $after.Root $name) -Destination (Join-Path $feed $name) }
$fixtures=Join-Path $destination 'fixtures'; $null=New-Item -ItemType Directory -Path $fixtures
Copy-Item -LiteralPath (Join-Path $repository 'tests/PhotoArchive.IntegrationTests/Fixtures/inspection-red.heic') -Destination (Join-Path $fixtures 'inspection.heic')
foreach ($ext in @('mp4','avi')) { Copy-Item -LiteralPath (Join-Path $repository ('tests/PhotoArchive.Gui.Tests/Fixtures/playback.'+$ext)) -Destination (Join-Path $fixtures ('playback.'+$ext)) }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'verify-clean-windows.ps1') -Destination (Join-Path $destination 'verify-clean-windows.ps1')
$readme=Get-Content -LiteralPath (Join-Path $repository 'docs/clean-windows-testing.md') -Raw
# The portable kit has no repository document tree; retain reference labels without broken local links.
$readme=[regex]::Replace($readme,'\[([^\]]+)\]\((?!https?://)[^)]+\)','$1 (repository documentation)')
[IO.File]::WriteAllText((Join-Path $destination 'README.md'),$readme,[Text.UTF8Encoding]::new($false))
$files=@(Get-PhotoArchiveArtifactInventory $destination)
[ordered]@{SchemaVersion=1;Purpose='Disposable test kit, not an official release';BeforeVersion=$before.Manifest.Version;AfterVersion=$after.Manifest.Version;
    BeforeSourceCommit=$before.Manifest.SourceCommit;AfterSourceCommit=$after.Manifest.SourceCommit;SourceDirty=([bool]$before.Manifest.SourceDirty -or [bool]$after.Manifest.SourceDirty);
    Channel=$before.Manifest.Channel;UpdatePackage=$after.PackageName;UpdateFeed=$after.FeedName;Files=$files} |
    ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $destination 'kit-manifest.json') -Encoding utf8
Write-Output $destination
if ($CreateZip) {
    $zip=$destination+'.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($destination,$zip,[IO.Compression.CompressionLevel]::NoCompression,$false)
    Write-Output ('ZIP: '+$zip)
    Write-Output ('SHA256: '+(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant())
}
