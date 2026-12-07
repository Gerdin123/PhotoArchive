#Requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackagePath, [string]$OutputDirectory, [switch]$AllowDirty)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw 'Build the Windows installer on Windows.' }
$repository = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'packaging/Release.Common.psm1') -Force
$settings = Get-PhotoArchiveReleaseSettings $repository
$package = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
$manifest = Test-PhotoArchiveProductionPayload -PackagePath $package -AllowDirty:$AllowDirty
foreach ($property in @('Version','Product','Publisher','PackageId','UserDataDirectoryName')) {
    if ($manifest.$property -ne $settings.$property) { throw ('Production identity differs from packaging settings: ' + $property) }
}
if ($manifest.UpdaterSdkVersion -ne $settings.PackagingToolVersion -or $manifest.UpdateChannel -ne $settings.Channel -or $manifest.UpdateRepository -ne $settings.UpdateRepository) {
    throw 'Production updater settings differ from the pinned packaging settings.'
}
$sdkPath = Join-Path $package 'Velopack.dll'
if (-not (Test-Path -LiteralPath $sdkPath) -or [Diagnostics.FileVersionInfo]::GetVersionInfo($sdkPath).ProductVersion.Split('+')[0] -ne $settings.PackagingToolVersion) {
    throw 'The verified production folder must contain the pinned Velopack SDK.'
}
if (-not $OutputDirectory) { $OutputDirectory = 'artifacts/releases/{0}/setup' -f $settings.Version }
$destination = Resolve-PhotoArchiveArtifactDirectory $repository $OutputDirectory
$icon = Join-Path $repository 'src/PhotoArchive.App/Assets/photoarchive.ico'
Push-Location $repository
try {
    & dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw 'Cannot restore the pinned packaging CLI.' }
    & dotnet tool run vpk -- pack --packId $settings.PackageId --packVersion $settings.Version --packDir $package --mainExe PhotoArchive.App.exe --packTitle $settings.Product --packAuthors $settings.Publisher --runtime win-x64 --channel $settings.Channel --icon $icon --shortcuts 'Desktop,StartMenuRoot' --delta None --noPortable --outputDir $destination
    if ($LASTEXITCODE -ne 0) { throw 'Installer packaging failed; incomplete output is retained for diagnosis.' }
    $setups = @(Get-ChildItem -LiteralPath $destination -Filter '*Setup.exe' -File)
    if ($setups.Count -ne 1) { throw 'Expected one generated Windows setup executable.' }
    Copy-Item -LiteralPath $setups[0].FullName -Destination (Join-Path $destination 'PhotoArchive-Setup.exe')
    if (-not (Test-Path -LiteralPath (Join-Path $destination ('releases.' + $settings.Channel + '.json')))) { throw 'The required update feed is missing.' }
    if (@(Get-ChildItem -LiteralPath $destination -Filter '*-full.nupkg' -File).Count -ne 1) { throw 'The full update package is missing or ambiguous.' }
    $null = Test-PhotoArchiveProductionPayload -PackagePath $package -AllowDirty:$AllowDirty
    $files = @(Get-PhotoArchiveArtifactInventory -PackagePath $destination)
    [ordered]@{
        SchemaVersion=1; Version=$settings.Version; PackageId=$settings.PackageId; Product=$settings.Product; Publisher=$settings.Publisher
        Channel=$settings.Channel; UpdateRepository=$settings.UpdateRepository; PackagingToolVersion=$settings.PackagingToolVersion
        LicenseCollectionComplete=[bool]$manifest.LicenseCollectionComplete; RedistributionReviewComplete=[bool]$manifest.RedistributionReviewComplete
        SourceCommit=$manifest.SourceCommit; SourceDirty=$manifest.SourceDirty; ProductionManifestSha256=(Get-FileHash -LiteralPath (Join-Path $package 'release-manifest.json') -Algorithm SHA256).Hash.ToLowerInvariant()
        IconSha256=(Get-FileHash -LiteralPath $icon -Algorithm SHA256).Hash.ToLowerInvariant(); Signed=$false
        Notes='Unsigned beta/test installer. Installation, update and clean-machine certification are separate checks.'; Files=$files
    } | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath (Join-Path $destination 'installer-manifest.json') -Encoding utf8
    Write-Output "Built local installer: $(Join-Path $destination 'PhotoArchive-Setup.exe')"
} finally { Pop-Location }
