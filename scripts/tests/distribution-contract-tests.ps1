#Requires -Version 7.0
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot '../packaging/Release.Common.psm1') -Force
Import-Module (Join-Path $PSScriptRoot '../packaging/Distribution.psm1') -Force
$repository=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$root=Join-Path $repository ('obj/distribution-contract-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $root
$installer=Join-Path $root 'installer'
$null=New-Item -ItemType Directory -Path $installer
$artifactRoot=Join-Path $repository ('artifacts/releases/distribution-contract-'+[Guid]::NewGuid().ToString('N'))
function Expect-Failure([scriptblock]$Action,[string]$Pattern) {
    try { $null=& $Action } catch { if ($_.Exception.Message -like $Pattern) { return }; throw }
    throw ('Expected failure: '+$Pattern)
}
function Write-Fixture([string]$Version,[bool]$Dirty=$false) {
    $channel=if ($Version.Contains('-')) { 'win-x64-beta' } else { 'win-x64-stable' }
    $package='PhotoArchive.Desktop-'+$Version+'-'+$channel+'-full.nupkg'
    'fixture installer' | Set-Content -LiteralPath (Join-Path $installer 'PhotoArchive-Setup.exe')
    'fixture package content' | Set-Content -LiteralPath (Join-Path $installer $package)
    $entry=[ordered]@{PackageId='PhotoArchive.Desktop';Version=$Version;Type='Full';FileName=$package;SHA1=(Get-FileHash (Join-Path $installer $package) -Algorithm SHA1).Hash;SHA256=(Get-FileHash (Join-Path $installer $package) -Algorithm SHA256).Hash;Size=(Get-Item (Join-Path $installer $package)).Length}
    @{Assets=@($entry)} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $installer ('releases.'+$channel+'.json'))
    $files=@(Get-PhotoArchiveArtifactInventory $installer | Where-Object Path -NE 'installer-manifest.json')
    @{SchemaVersion=1;PackageId='PhotoArchive.Desktop';Version=$Version;Product='PhotoArchive';Publisher='PhotoArchive';Channel=$channel;UpdateRepository='https://github.com/Gerdin123/PhotoArchive';SourceCommit=('a'*40);SourceDirty=$Dirty;RedistributionReviewComplete=$true;Signed=$false;Files=$files} |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $installer 'installer-manifest.json')
}
try {
    $notes=Join-Path $root 'notes.md'; 'Fixture release notes' | Set-Content -LiteralPath $notes
    Write-Fixture '1.0.0-beta.1'
    $checked=Test-PhotoArchiveInstaller $installer
    if (-not $checked.Prerelease) { throw 'Beta treated as stable.' }
    $distribution=New-PhotoArchiveDistribution $installer $notes $repository ($artifactRoot+'/beta')
    $release=Test-PhotoArchiveDistribution $distribution
    if (-not $release.Prerelease -or $release.Tag -ne 'v1.0.0-beta.1') { throw 'Unexpected release identity.' }
    & (Join-Path $PSScriptRoot '../create-github-release.ps1') -DistributionPath $distribution -WhatIf
    Expect-Failure { New-PhotoArchiveDistribution $installer $notes $repository ($artifactRoot+'/beta') } '*already exists*'
    Add-Content -LiteralPath (Join-Path $distribution 'PhotoArchive-Setup.exe') -Value 'changed'
    Expect-Failure { Test-PhotoArchiveDistribution $distribution } 'Distribution file changed*'
    Add-Content -LiteralPath (Join-Path $installer 'PhotoArchive-Setup.exe') -Value 'changed'
    Expect-Failure { Test-PhotoArchiveInstaller $installer } 'Installer file changed*'
    Write-Fixture '1.0.0-beta.1' $true
    Expect-Failure { Test-PhotoArchiveInstaller $installer } 'Dirty-source*'
    $dirty=New-PhotoArchiveDistribution $installer $notes $repository ($artifactRoot+'/dirty') -AllowDirty
    Expect-Failure { Test-PhotoArchiveDistribution $dirty } 'Only an official*'
    Write-Fixture '1.0.0-beta.1'
    $manifestPath=Join-Path $installer 'installer-manifest.json'
    $manifest=Get-Content $manifestPath -Raw | ConvertFrom-Json
    $manifest.Channel='win-x64-stable'; $manifest | ConvertTo-Json -Depth 5 | Set-Content $manifestPath
    Expect-Failure { Test-PhotoArchiveInstaller $installer } 'Installer version and update channel differ*'
    Write-Fixture '1.0.0-beta.1'
    $manifest=Get-Content $manifestPath -Raw | ConvertFrom-Json
    $manifest.Files[0].Path='../escape'; $manifest | ConvertTo-Json -Depth 5 | Set-Content $manifestPath
    Expect-Failure { Test-PhotoArchiveInstaller $installer } 'Unsafe or duplicate*'
    Write-Fixture '1.0.0-beta.1'
    $feedPath=Join-Path $installer 'releases.win-x64-beta.json'
    $feed=Get-Content $feedPath -Raw | ConvertFrom-Json; $feed.Assets[0].SHA1=('0'*40)
    $feed | ConvertTo-Json -Depth 5 | Set-Content $feedPath
    $manifest=Get-Content $manifestPath -Raw | ConvertFrom-Json
    $manifest.Files=@(Get-PhotoArchiveArtifactInventory $installer | Where-Object Path -NE 'installer-manifest.json')
    $manifest | ConvertTo-Json -Depth 5 | Set-Content $manifestPath
    Expect-Failure { Test-PhotoArchiveInstaller $installer } 'Feed package size/hash differs*'
    Write-Fixture '1.0.0-beta.1'
    $manifest=Get-Content $manifestPath -Raw | ConvertFrom-Json
    $manifest.RedistributionReviewComplete=$false; $manifest | ConvertTo-Json -Depth 5 | Set-Content $manifestPath
    Expect-Failure { Test-PhotoArchiveInstaller $installer } 'Complete the recorded redistribution review*'
    $unreviewed=New-PhotoArchiveDistribution $installer $notes $repository ($artifactRoot+'/unreviewed') -AllowDirty
    Expect-Failure { Test-PhotoArchiveDistribution $unreviewed } 'Only an official*'
    # A separate stable fixture proves channel selection independent of beta files.
    $installer=Join-Path $root 'stable'; $null=New-Item -ItemType Directory -Path $installer
    Write-Fixture '1.0.0'
    $stable=New-PhotoArchiveDistribution $installer $notes $repository ($artifactRoot+'/stable')
    if ((Test-PhotoArchiveDistribution $stable).Prerelease) { throw 'Stable treated as beta.' }
    'Distribution contracts passed: beta/stable, hashes, feed package integrity, dirty-source refusal, safe paths, overwrite refusal and draft WhatIf.'
} finally {
    foreach ($pair in @(@($root,(Join-Path $repository 'obj')),@($artifactRoot,(Join-Path $repository 'artifacts/releases')))) {
        if (Test-Path -LiteralPath $pair[0]) {
            $resolved=(Resolve-Path -LiteralPath $pair[0]).ProviderPath
            $allowed=[IO.Path]::GetFullPath($pair[1]).TrimEnd('\')
            if (-not $resolved.StartsWith($allowed+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe distribution fixture cleanup.' }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
