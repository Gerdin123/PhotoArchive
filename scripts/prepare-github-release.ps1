#Requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$InstallerPath,[Parameter(Mandatory)][string]$NotesPath,[string]$OutputDirectory,[switch]$AllowDirty)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$repository=Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'packaging/Release.Common.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'packaging/Distribution.psm1') -Force
$installer=Test-PhotoArchiveInstaller $InstallerPath -AllowDirty:$AllowDirty
if (-not $OutputDirectory) { $OutputDirectory='artifacts/releases/'+$installer.Manifest.Version+'/distribution' }
New-PhotoArchiveDistribution -InstallerPath $InstallerPath -NotesPath $NotesPath -RepositoryPath $repository -OutputDirectory $OutputDirectory -AllowDirty:$AllowDirty
