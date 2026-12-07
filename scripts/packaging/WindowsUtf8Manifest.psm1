Set-StrictMode -Version Latest
function Set-PhotoArchiveUtf8Manifest {
    param([Parameter(Mandatory)][string]$Executable,[Parameter(Mandatory)][string]$EvidenceDirectory)
    if (-not $IsWindows) { throw 'Windows executable resource editing requires Windows.' }
    if ((Get-Item -LiteralPath $Executable).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Vendor executable must not be a link.' }
    if ((Get-AuthenticodeSignature -LiteralPath $Executable).SignerCertificate) { throw 'Do not modify a signed vendor executable.' }
    if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Compatibility evidence exists; do not patch a reused package.' }
    if (-not ('PhotoArchive.Packaging.WindowsUtf8Manifest' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'WindowsUtf8Manifest.cs') }
    $before=(Get-FileHash -LiteralPath $Executable -Algorithm SHA256).Hash.ToLowerInvariant()
    [PhotoArchive.Packaging.WindowsUtf8Manifest]::Apply([IO.Path]::GetFullPath($Executable),[IO.Path]::GetFullPath($EvidenceDirectory))
    [pscustomobject]@{OriginalSha256=$before;PackagedSha256=(Get-FileHash -LiteralPath $Executable -Algorithm SHA256).Hash.ToLowerInvariant();Change='Windows application manifest activeCodePage=UTF-8; executable code unchanged'}
}
Export-ModuleMember -Function Set-PhotoArchiveUtf8Manifest
