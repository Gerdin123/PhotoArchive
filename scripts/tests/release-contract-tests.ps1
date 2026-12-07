#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot '../packaging/Release.Common.psm1') -Force
$root = Join-Path ([IO.Path]::GetTempPath()) ('photoarchive-release-contract-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
$junction = $null
function Expect-Failure([scriptblock]$Action, [string]$Pattern) {
    try { $null = & $Action } catch { if ($_.Exception.Message -like $Pattern) { return }; throw }
    throw "Expected failure matching: $Pattern"
}
try {
    foreach ($folder in @('eng','.config','src/PhotoArchive.Preprocessor','src/PhotoArchive.App','artifacts/releases/new-package')) {
        $null = New-Item -ItemType Directory -Path (Join-Path $root $folder) -Force
    }
    '<Project><PropertyGroup><Product>PhotoArchive</Product><Company>PhotoArchive</Company><PhotoArchivePackageId>PhotoArchive.Desktop</PhotoArchivePackageId><PhotoArchiveDataDirectoryName>PhotoArchive</PhotoArchiveDataDirectoryName><PhotoArchiveUpdateRepositoryUrl>https://github.com/Gerdin123/PhotoArchive</PhotoArchiveUpdateRepositoryUrl><Version>1.0.0-beta.1</Version><AssemblyVersion>1.0.0.0</AssemblyVersion><FileVersion>1.0.0.0</FileVersion></PropertyGroup></Project>' | Set-Content (Join-Path $root 'eng/Version.props')
    "[package]`nname = `"test`"`nversion = `"1.0.0-beta.1`"" | Set-Content (Join-Path $root 'src/PhotoArchive.Preprocessor/Cargo.toml')
    '{"tools":{"vpk":{"version":"1.2.161"}}}' | Set-Content (Join-Path $root '.config/dotnet-tools.json')
    '<Project><ItemGroup><PackageReference Include="Velopack" Version="1.2.161" /></ItemGroup></Project>' | Set-Content (Join-Path $root 'src/PhotoArchive.App/PhotoArchive.App.csproj')
    if ((Get-PhotoArchiveReleaseSettings $root).Version -ne '1.0.0-beta.1') { throw 'Valid release rejected.' }
    $valid = Get-Content -LiteralPath (Join-Path $root 'eng/Version.props') -Raw
    $appProject = Join-Path $root 'src/PhotoArchive.App/PhotoArchive.App.csproj'
    $validApp = Get-Content -LiteralPath $appProject -Raw
    $validApp.Replace('1.2.161', '1.2.999') | Set-Content -LiteralPath $appProject
    Expect-Failure { Get-PhotoArchiveReleaseSettings $root } 'Pin the Velopack SDK*'
    $validApp | Set-Content -LiteralPath $appProject
    foreach ($badRepository in @('http://github.com/owner/repo', 'https://fixture:token@github.com/owner/repo', 'https://github.com/owner/repo?token=fixture', 'https://example.invalid/owner/repo')) {
        $valid.Replace('https://github.com/Gerdin123/PhotoArchive', $badRepository) | Set-Content (Join-Path $root 'eng/Version.props')
        Expect-Failure { Get-PhotoArchiveReleaseSettings $root } 'Use an HTTPS public GitHub*'
    }
    $valid | Set-Content (Join-Path $root 'eng/Version.props')
    if ((Get-PhotoArchiveReleaseSettings $root).Channel -ne 'win-x64-beta') { throw 'Prerelease channel differs.' }
    $valid.Replace('<Company>PhotoArchive</Company>', '<Company> </Company>') | Set-Content (Join-Path $root 'eng/Version.props')
    Expect-Failure { Get-PhotoArchiveReleaseSettings $root } 'Product and Company*'
    $valid.Replace('<PhotoArchivePackageId>PhotoArchive.Desktop</PhotoArchivePackageId>', '<PhotoArchivePackageId>PhotoArchive</PhotoArchivePackageId>') | Set-Content (Join-Path $root 'eng/Version.props')
    Expect-Failure { Get-PhotoArchiveReleaseSettings $root } 'Preserve the stable*'
    foreach ($invalid in @('../escape','1.0.0-beta.01','1.0.0+metadata')) {
        $valid.Replace('1.0.0-beta.1', $invalid) | Set-Content (Join-Path $root 'eng/Version.props')
        Expect-Failure { Get-PhotoArchiveReleaseSettings $root } '*'
    }
    $valid.Replace('<FileVersion>1.0.0.0</FileVersion>', '<FileVersion>2.0.0.0</FileVersion>') | Set-Content (Join-Path $root 'eng/Version.props')
    Expect-Failure { Get-PhotoArchiveReleaseSettings $root } 'AssemblyVersion and FileVersion*'
    $valid | Set-Content (Join-Path $root 'eng/Version.props')
    '{"tools":{"vpk":{"version":"1.*"}}}' | Set-Content (Join-Path $root '.config/dotnet-tools.json')
    Expect-Failure { Get-PhotoArchiveReleaseSettings $root } 'Pin a stable*'
    '{"tools":{"vpk":{"version":"1.2.161"}}}' | Set-Content (Join-Path $root '.config/dotnet-tools.json')
    "[package]`nversion = `"0.1.0`"" | Set-Content (Join-Path $root 'src/PhotoArchive.Preprocessor/Cargo.toml')
    Expect-Failure { Get-PhotoArchiveReleaseSettings $root } 'Cargo package version*'
    Expect-Failure { Resolve-PhotoArchiveArtifactDirectory $root 'src/overwrite' } 'Release output must*'
    Expect-Failure { Resolve-PhotoArchiveArtifactDirectory $root 'artifacts/releases/../../../escape' } 'Release output must*'
    Expect-Failure { Resolve-PhotoArchiveArtifactDirectory $root 'artifacts/releases/new-package' } 'Release output already exists*'
    $resolved = Resolve-PhotoArchiveArtifactDirectory $root 'artifacts/releases/valid output'
    if ($resolved -ne (Join-Path $root 'artifacts/releases/valid output')) { throw 'Output resolution differs.' }
    $payload = Join-Path $root 'artifacts/releases/verified-payload'
    $null = New-Item -ItemType Directory -Path $payload
    [IO.File]::WriteAllBytes((Join-Path $payload 'payload.bin'), [byte[]]@(1,2,3))
    Expect-Failure { Test-PhotoArchiveProductionPayload $payload } 'A verified production manifest*'
    $payloadManifest = @{PackageSmokePassed=$true;DependencyPackagingComplete=$true;SourceDirty=$false;Files=@(Get-PhotoArchiveArtifactInventory $payload)}
    $payloadManifest | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $payload 'release-manifest.json')
    $null = Test-PhotoArchiveProductionPayload $payload
    $payloadManifest.SourceDirty=$true
    $payloadManifest | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $payload 'release-manifest.json')
    Expect-Failure { Test-PhotoArchiveProductionPayload $payload } 'Dirty-source production*'
    $null = Test-PhotoArchiveProductionPayload $payload -AllowDirty
    [IO.File]::WriteAllBytes((Join-Path $payload 'payload.bin'), [byte[]]@(1,2,4))
    Expect-Failure { Test-PhotoArchiveProductionPayload $payload -AllowDirty } 'Production payload changed*'
    'extra fixture' | Set-Content (Join-Path $payload 'extra.bin')
    Expect-Failure { Test-PhotoArchiveProductionPayload $payload -AllowDirty } 'Production payload files differ*'
    $package = Join-Path $root 'artifacts/releases/new-package'
    [IO.File]::WriteAllBytes((Join-Path $package 'original.bin'), [byte[]]@(1,2,3))
    $first = @(Get-PhotoArchiveArtifactInventory $package)
    if ($first.Count -ne 1 -or $first[0].Sha256 -ne '039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81') { throw 'Artifact hashing failed.' }
    [IO.File]::WriteAllBytes((Join-Path $package 'original.bin'), [byte[]]@(1,2,4))
    if ((Get-PhotoArchiveArtifactInventory $package).Sha256 -eq $first[0].Sha256) { throw 'Changed artifact was not detected.' }
    'test' | Set-Content (Join-Path $package 'PhotoArchive.Core.Tests.dll')
    Expect-Failure { Get-PhotoArchiveArtifactInventory $package } 'Development/test artifact*'
    Remove-Item -LiteralPath (Join-Path $package 'PhotoArchive.Core.Tests.dll')
    'fixture database' | Set-Content (Join-Path $package 'archive.db')
    Expect-Failure { Get-PhotoArchiveArtifactInventory $package } 'User data must not*'
    Remove-Item -LiteralPath (Join-Path $package 'archive.db')
    '{"fixture":"settings"}' | Set-Content (Join-Path $package 'settings.json')
    Expect-Failure { Get-PhotoArchiveArtifactInventory $package } 'User data must not*'
    if ($IsWindows) {
        $outside = Join-Path $root 'elsewhere'
        $null = New-Item -ItemType Directory -Path $outside
        $junction = Join-Path $package 'redirect'
        $null = New-Item -ItemType Junction -Path $junction -Target $outside
        Expect-Failure { Resolve-PhotoArchiveArtifactDirectory $root 'artifacts/releases/new-package/redirect/escape' } 'Release output must not traverse*'
        Expect-Failure { Get-PhotoArchiveArtifactInventory $package } 'Release files must not contain*'
        Remove-Item -LiteralPath $junction -Force
        $junction = $null
    }
    'Release contracts passed: versions, mismatch refusal, path boundaries, overwrite refusal, artifact hashes and test-file exclusion.'
} finally {
    if ($junction -and (Test-Path -LiteralPath $junction)) { Remove-Item -LiteralPath $junction -Force }
    $absolute = (Resolve-Path -LiteralPath $root).ProviderPath
    $allowed = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if (-not $absolute.StartsWith($allowed + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
