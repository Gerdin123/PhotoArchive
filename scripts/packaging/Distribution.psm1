Set-StrictMode -Version Latest

function Test-PhotoArchiveInstaller {
    param([Parameter(Mandatory)][string]$Path, [switch]$AllowDirty)
    $root=(Resolve-Path -LiteralPath $Path).ProviderPath
    $manifestPath=Join-Path $root 'installer-manifest.json'
    $manifest=Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.SchemaVersion -ne 1 -or $manifest.PackageId -ne 'PhotoArchive.Desktop' -or
        $manifest.Product -ne 'PhotoArchive' -or $manifest.Publisher -ne 'PhotoArchive' -or
        $manifest.SourceCommit -notmatch '^[a-f0-9]{40}$') { throw 'Invalid installer identity/provenance.' }
    if ($manifest.SourceDirty -and -not $AllowDirty) { throw 'Dirty-source installers are test-only; an official release requires committed source.' }
    $reviewed=$manifest.PSObject.Properties['RedistributionReviewComplete'] -and $manifest.RedistributionReviewComplete
    if (-not $reviewed -and -not $AllowDirty) { throw 'Complete the recorded redistribution review before preparing an official release.' }
    $version=[System.Management.Automation.SemanticVersion]::Parse($manifest.Version)
    $channel=if ($version.PreReleaseLabel) { 'win-x64-beta' } else { 'win-x64-stable' }
    if ($manifest.Channel -ne $channel) { throw 'Installer version and update channel differ.' }
    $uri=[uri]$manifest.UpdateRepository
    if (-not $uri.IsAbsoluteUri -or $uri.Scheme -ne 'https' -or $uri.Host -ne 'github.com' -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or
        $uri.AbsolutePath -notmatch '^/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Invalid public release repository.' }
    $files=@(Get-PhotoArchiveArtifactInventory $root | Where-Object Path -NE 'installer-manifest.json')
    $expected=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest.Files) {
        if ($entry.Path -notmatch '^[A-Za-z0-9_.-]+$' -or -not $expected.TryAdd($entry.Path,$entry)) { throw 'Unsafe or duplicate installer inventory path.' }
    }
    if ($files.Count -ne $expected.Count) { throw 'Installer inventory count differs.' }
    foreach ($file in $files) {
        if (-not $expected.ContainsKey($file.Path) -or $expected[$file.Path].Bytes -ne $file.Bytes -or $expected[$file.Path].Sha256 -ne $file.Sha256) {
            throw ('Installer file changed: ' + $file.Path)
        }
    }
    $feedName='releases.' + $channel + '.json'
    if (-not $expected.ContainsKey('PhotoArchive-Setup.exe') -or -not $expected.ContainsKey($feedName)) { throw 'Required setup/feed file is missing.' }
    $feed=Get-Content -LiteralPath (Join-Path $root $feedName) -Raw | ConvertFrom-Json
    $assets=@($feed.Assets)
    if ($assets.Count -ne 1) { throw 'Expected one full release entry; delta generation is disabled.' }
    $asset=$assets[0]
    $package='PhotoArchive.Desktop-' + $manifest.Version + '-' + $channel + '-full.nupkg'
    if ($asset.Type -ne 'Full' -or $asset.PackageId -ne $manifest.PackageId -or $asset.Version -ne $manifest.Version -or $asset.FileName -ne $package -or
        -not $expected.ContainsKey($package)) { throw 'Feed identity/version/package differs.' }
    $packagePath=Join-Path $root $package
    if ($asset.Size -ne $expected[$package].Bytes -or $asset.SHA256 -ne $expected[$package].Sha256 -or
        $asset.SHA1 -ne (Get-FileHash -LiteralPath $packagePath -Algorithm SHA1).Hash) { throw 'Feed package size/hash differs.' }
    [pscustomobject]@{Root=$root;Manifest=$manifest;FeedName=$feedName;PackageName=$package;Repository=$uri.AbsolutePath.TrimStart('/');Prerelease=[bool]$version.PreReleaseLabel}
}

function New-PhotoArchiveDistribution {
    param([Parameter(Mandatory)][string]$InstallerPath,[Parameter(Mandatory)][string]$NotesPath,
        [Parameter(Mandatory)][string]$RepositoryPath,[Parameter(Mandatory)][string]$OutputDirectory,[switch]$AllowDirty)
    $installer=Test-PhotoArchiveInstaller $InstallerPath -AllowDirty:$AllowDirty
    $notes=Get-Content -LiteralPath $NotesPath -Raw
    if ([string]::IsNullOrWhiteSpace($notes)) { throw 'Release notes must not be empty.' }
    $destination=Resolve-PhotoArchiveArtifactDirectory $RepositoryPath $OutputDirectory
    $null=New-Item -ItemType Directory -Path $destination
    foreach ($name in @('PhotoArchive-Setup.exe',$installer.FeedName,$installer.PackageName,'installer-manifest.json')) {
        Copy-Item -LiteralPath (Join-Path $installer.Root $name) -Destination (Join-Path $destination $name)
    }
    [IO.File]::WriteAllText((Join-Path $destination 'release-notes.md'),$notes,[Text.UTF8Encoding]::new($false))
    $files=@(Get-PhotoArchiveArtifactInventory $destination)
    $checksums=@($files | ForEach-Object { $_.Sha256 + '  ' + $_.Path })
    [IO.File]::WriteAllLines((Join-Path $destination 'SHA256SUMS.txt'),$checksums,[Text.UTF8Encoding]::new($false))
    $files=@(Get-PhotoArchiveArtifactInventory $destination)
    [ordered]@{SchemaVersion=1;Version=$installer.Manifest.Version;Tag=('v'+$installer.Manifest.Version);Repository=$installer.Repository;
        Prerelease=$installer.Prerelease;Channel=$installer.Manifest.Channel;SourceCommit=$installer.Manifest.SourceCommit;
        TestOnly=([bool]$installer.Manifest.SourceDirty -or -not ($installer.Manifest.PSObject.Properties['RedistributionReviewComplete'] -and $installer.Manifest.RedistributionReviewComplete));Signed=[bool]$installer.Manifest.Signed;Files=$files} |
        ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $destination 'distribution-manifest.json') -Encoding utf8
    $destination
}

function Test-PhotoArchiveDistribution {
    param([Parameter(Mandatory)][string]$Path)
    $root=(Resolve-Path -LiteralPath $Path).ProviderPath
    $manifest=Get-Content -LiteralPath (Join-Path $root 'distribution-manifest.json') -Raw | ConvertFrom-Json
    if ($manifest.SchemaVersion -ne 1 -or $manifest.TestOnly) { throw 'Only an official clean-source distribution may be uploaded.' }
    $expected=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest.Files) {
        if ($entry.Path -notmatch '^[A-Za-z0-9_.-]+$' -or -not $expected.TryAdd($entry.Path,$entry)) { throw 'Unsafe or duplicate distribution path.' }
    }
    $actual=@(Get-PhotoArchiveArtifactInventory $root | Where-Object Path -NE 'distribution-manifest.json')
    if ($actual.Count -ne $expected.Count) { throw 'Distribution file count differs.' }
    foreach ($file in $actual) {
        if (-not $expected.ContainsKey($file.Path) -or $expected[$file.Path].Bytes -ne $file.Bytes -or $expected[$file.Path].Sha256 -ne $file.Sha256) { throw ('Distribution file changed: ' + $file.Path) }
    }
    # Validate the original inventory against the selected subset without copying unchecked paths.
    $installer=Get-Content -LiteralPath (Join-Path $root 'installer-manifest.json') -Raw | ConvertFrom-Json
    if ($installer.SourceDirty -or -not $installer.PSObject.Properties['RedistributionReviewComplete'] -or -not $installer.RedistributionReviewComplete -or $manifest.SourceCommit -ne $installer.SourceCommit -or $manifest.Version -ne $installer.Version -or
        $manifest.Tag -ne ('v'+$installer.Version) -or $manifest.Channel -ne $installer.Channel -or
        ('https://github.com/'+$manifest.Repository) -ne $installer.UpdateRepository -or
        $manifest.Prerelease -ne $installer.Version.Contains('-')) { throw 'Distribution provenance/channel differs.' }
    foreach ($name in @('PhotoArchive-Setup.exe',('releases.'+$manifest.Channel+'.json'),('PhotoArchive.Desktop-'+$manifest.Version+'-'+$manifest.Channel+'-full.nupkg'))) {
        $original=@($installer.Files | Where-Object Path -EQ $name)
        if ($original.Count -ne 1 -or -not $expected.ContainsKey($name) -or $original[0].Sha256 -ne $expected[$name].Sha256) { throw 'Distribution differs from the verified installer.' }
    }
    $manifest
}

Export-ModuleMember -Function Test-PhotoArchiveInstaller,New-PhotoArchiveDistribution,Test-PhotoArchiveDistribution
