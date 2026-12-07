Set-StrictMode -Version Latest

function Install-PhotoArchiveExifTool {
    param([Parameter(Mandatory)]$Dependency, [Parameter(Mandatory)][string]$PackagePath,
          [Parameter(Mandatory)][string]$ArchivePath)
    if ($Dependency.Sha256 -notmatch '^[0-9a-f]{64}$') { throw 'Invalid pinned ExifTool checksum.' }
    if (-not (Test-Path -LiteralPath $ArchivePath -PathType Leaf)) {
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $ArchivePath) -Force
        Invoke-WebRequest -Uri $Dependency.Url -OutFile $ArchivePath -TimeoutSec 45
    }
    $actual = (Get-FileHash -LiteralPath $ArchivePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Dependency.Sha256) {
        throw 'ExifTool archive checksum differs. Download the official Windows x64 ZIP and pass -ExifToolArchivePath; HTML download pages are not accepted.'
    }
    $destination = Join-Path ([IO.Path]::GetFullPath($PackagePath)) 'tools/exiftool'
    $ancestor = Split-Path -Parent $destination
    while ($ancestor) {
        if ((Test-Path -LiteralPath $ancestor) -and ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'ExifTool destination must not traverse symlinks or junctions.'
        }
        $ancestor = Split-Path -Parent $ancestor
    }
    if (Test-Path -LiteralPath $destination) { throw 'Bundled ExifTool destination already exists.' }
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $ArchivePath).ProviderPath)
    try {
        if ($zip.Entries.Count -gt 10000) { throw 'ExifTool archive exceeds extraction bounds.' }
        $launchers = @($zip.Entries | Where-Object { [IO.Path]::GetFileName($_.FullName.Replace('\','/')) -in @('exiftool(-k).exe','exiftool.exe') })
        if ($launchers.Count -ne 1) { throw 'Unrecognized ExifTool archive layout.' }
        $launcher = $launchers[0].FullName.Replace('\','/')
        $prefix = $launcher.Substring(0, $launcher.LastIndexOf('/') + 1)
        $mappings = @(); $reserved = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        [long]$bytes = 0
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName.Replace('\','/')
            if ($name.StartsWith('/') -or $name.Contains(':') -or ($name.Split('/') -contains '..') -or (($entry.ExternalAttributes -shr 16) -band 0xf000) -eq 0xa000) {
                throw 'Unsafe path/link in ExifTool archive.'
            }
            if ($name.EndsWith('/')) { continue }
            $bytes += $entry.Length
            if ($bytes -gt 256MB -or $mappings.Count -ge 5000) { throw 'ExifTool archive exceeds extraction bounds.' }
            $relative = if (-not $prefix -or $name.StartsWith($prefix, [StringComparison]::Ordinal)) { $name.Substring($prefix.Length) } else { 'distribution/' + $name }
            if ($name -eq $launcher) { $relative = 'exiftool.exe' }
            $path = [IO.Path]::GetFullPath((Join-Path $destination $relative))
            if (-not $path.StartsWith($destination + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or -not $reserved.Add($path)) { throw 'Conflicting/unsafe extracted destination.' }
            $mappings += [pscustomobject]@{Entry=$entry;Path=$path}
        }
        if (-not @($mappings | Where-Object { $_.Path -like '*exiftool_files*' }).Count) { throw 'ExifTool support files are missing.' }
        # Validate every entry before creating or publishing any extracted file.
        foreach ($mapping in $mappings) {
            $null = New-Item -ItemType Directory -Path (Split-Path -Parent $mapping.Path) -Force
            $inputStream = $mapping.Entry.Open()
            try {
                $outputStream = [IO.File]::Open($mapping.Path, [IO.FileMode]::CreateNew)
                try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
            } finally { $inputStream.Dispose() }
        }
        $compatibility=@()
        if ($Dependency.PSObject.Properties['WindowsUtf8Manifest'] -and $Dependency.WindowsUtf8Manifest) {
            Import-Module (Join-Path $PSScriptRoot 'WindowsUtf8Manifest.psm1') -Force
            foreach ($relative in @('exiftool.exe','exiftool_files/perl.exe')) {
                $evidence=Join-Path $destination ('compatibility/'+[IO.Path]::GetFileNameWithoutExtension($relative))
                $change=Set-PhotoArchiveUtf8Manifest -Executable (Join-Path $destination $relative) -EvidenceDirectory $evidence
                $compatibility += [ordered]@{File=$relative;OriginalSha256=$change.OriginalSha256;PackagedSha256=$change.PackagedSha256;Change=$change.Change}
            }
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'WindowsUtf8Manifest.cs') -Destination (Join-Path $destination 'compatibility/WindowsUtf8Manifest.cs.txt')
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'WindowsUtf8Manifest.psm1') -Destination (Join-Path $destination 'compatibility/WindowsUtf8Manifest.psm1.txt')
            'Modified distribution: PhotoArchive enables the Windows UTF-8 process code page in ExifTool and Perl application manifests. Original vendor code, version and notices are retained. Before/after manifests, patch sources and binary hashes are supplied here; the original archive URL/checksum is in distribution-provenance.json. Windows 10 version 1903 or later is required for this per-process setting. No system locale setting is changed.' |
                Set-Content -LiteralPath (Join-Path $destination 'compatibility/README.txt') -Encoding utf8
        }
        @{Version=$Dependency.Version;Sha256=$actual;Source=$Dependency.Url;ChecksumSource=$Dependency.ChecksumSource;CompatibilityChanges=$compatibility} |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $destination 'distribution-provenance.json') -Encoding utf8
    } finally { $zip.Dispose() }
}

Export-ModuleMember -Function Install-PhotoArchiveExifTool
