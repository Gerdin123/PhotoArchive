#Requires -Version 7.0
[CmdletBinding()]
param([string]$OutputDirectory, [switch]$AllowDirty, [string]$ExifToolArchivePath)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Build this release on Windows x64.'
}
$repository = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'packaging/Release.Common.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'packaging/ExternalTools.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'packaging/Licenses.psm1') -Force
$settings = Get-PhotoArchiveReleaseSettings -RepositoryPath $repository
if (-not $OutputDirectory) { $OutputDirectory = 'artifacts/releases/{0}/win-x64' -f $settings.Version }
$destination = Resolve-PhotoArchiveArtifactDirectory -RepositoryPath $repository -OutputDirectory $OutputDirectory
Push-Location $repository
try {
    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Cannot identify source commit.' }
    $dirty = @(& git status --porcelain=v1 --untracked-files=normal).Count -ne 0
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect source state.' }
    if ($dirty -and -not $AllowDirty) { throw 'Commit source changes first, or explicitly use -AllowDirty for a test artifact.' }
    $sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Pinned .NET SDK is unavailable.' }
    $rust = (& rustc --version).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Rust compiler is unavailable.' }
    & dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw 'Cannot restore the pinned packaging tool.' }
    $null = & dotnet tool run vpk -- --help
    if ($LASTEXITCODE -ne 0) { throw 'The pinned packaging tool cannot run.' }
    $env:LC_ALL='C'; $env:LC_CTYPE='C'; $env:LANG='C'
    & dotnet publish src/PhotoArchive.App/PhotoArchive.App.csproj -p:PublishProfile=Production -p:DebugType=none -p:DebugSymbols=false -p:CopyOutputSymbolsToPublishDirectory=false -p:SourceRevisionId=$commit -o $destination
    if ($LASTEXITCODE -ne 0) { throw 'Production publish failed; output is incomplete and is retained for diagnosis.' }
    $dependency = (Get-Content 'eng/external-tools.json' -Raw | ConvertFrom-Json).ExifTool
    if (-not $ExifToolArchivePath) { $ExifToolArchivePath = Join-Path $repository ('artifacts/downloads/exiftool-' + $dependency.Version + '_64.zip') }
    Install-PhotoArchiveExifTool -Dependency $dependency -PackagePath $destination -ArchivePath $ExifToolArchivePath
    Copy-PhotoArchiveLicenseBundle -RepositoryPath $repository -PackagePath $destination
    $legalInventory=Get-Content -LiteralPath (Join-Path $destination 'licenses/inventory.json') -Raw | ConvertFrom-Json
    foreach ($name in @('PhotoArchive.App.exe','PhotoArchive.Cli.exe','Rust-preprocessor.exe','coreclr.dll','hostfxr.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $destination $name))) { throw "Missing release dependency: $name" }
    }
    foreach ($name in @('PhotoArchive.App.dll','PhotoArchive.Cli.dll','PhotoArchive.Core.dll','PhotoArchive.Infrastructure.dll')) {
        $identity = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $destination $name))
        if ($identity.ProductVersion.Split('+')[0] -ne $settings.Version -or $identity.FileVersion -ne $settings.AssemblyVersion -or
            $identity.ProductName -ne $settings.Product -or $identity.CompanyName -ne $settings.Publisher) {
            throw "Incorrect published version: $name"
        }
    }
    & (Join-Path $PSScriptRoot 'verify-windows-package.ps1') -PackagePath $destination -ExpectedVersion $settings.Version -VerifyBundledDependencies -ExpectedExifToolVersion $dependency.Version
    if ($LASTEXITCODE -ne 0) { throw 'Packaged smoke check failed.' }
    $inventory = @(Get-PhotoArchiveArtifactInventory -PackagePath $destination)
    $manifest = [ordered]@{
        LicenseCollectionComplete=[bool]$legalInventory.CollectionComplete
        RedistributionReviewComplete=[bool]$legalInventory.RedistributionReviewComplete
        SchemaVersion=1; Version=$settings.Version; AssemblyVersion=$settings.AssemblyVersion
        Product=$settings.Product; Publisher=$settings.Publisher
        PackageId=$settings.PackageId; UserDataDirectoryName=$settings.UserDataDirectoryName
        UpdateRepository=$settings.UpdateRepository; UpdateChannel=$settings.Channel; UpdaterSdkVersion=$settings.PackagingToolVersion
        SourceCommit=$commit; SourceDirty=$dirty; Configuration='Release'; RuntimeIdentifier='win-x64'
        SelfContained=$true; PackagingToolVersion=$settings.PackagingToolVersion; DotnetSdk=$sdk; RustCompiler=$rust
        BuiltUtc=[DateTimeOffset]::UtcNow.ToString('O'); PackageSmokePassed=$true
        DependencyPackagingComplete=$true; Notes='Bundled runtime smoke passed; clean-machine certification remains REL-08.'
        Files=$inventory
    }
    $manifest | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath (Join-Path $destination 'release-manifest.json') -Encoding utf8
    Write-Output "Verified production folder: $destination"
} finally { Pop-Location }
