#Requires -Version 7.0
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$DistributionPath)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'packaging/Release.Common.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'packaging/Distribution.psm1') -Force
$root=(Resolve-Path -LiteralPath $DistributionPath).ProviderPath
$release=Test-PhotoArchiveDistribution $root
$arguments=@('release','create',$release.Tag,'--repo',$release.Repository,'--target',$release.SourceCommit,'--draft','--latest=false','--title',('PhotoArchive '+$release.Version),'--notes-file',(Join-Path $root 'release-notes.md'))
if ($release.Prerelease) { $arguments+='--prerelease' }
$arguments+=@($release.Files | ForEach-Object { Join-Path $root $_.Path })
$arguments+=(Join-Path $root 'distribution-manifest.json')
if ($PSCmdlet.ShouldProcess(($release.Repository+' '+$release.Tag),'Create a new draft GitHub release with verified assets')) {
    & gh @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Draft creation failed. Inspect GitHub before retrying; no existing release or asset is overwritten.' }
}
