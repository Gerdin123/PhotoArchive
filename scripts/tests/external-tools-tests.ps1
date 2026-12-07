#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot '../packaging/ExternalTools.psm1') -Force
$root = Join-Path ([IO.Path]::GetTempPath()) ('photoarchive-bundle-test-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
function Expect-Failure([scriptblock]$Action, [string]$Pattern) {
    try { $null = & $Action } catch { if ($_.Exception.Message -like $Pattern) { return }; throw }
    throw "Expected failure matching: $Pattern"
}
function Make-Zip([string]$Path, [hashtable]$Contents) {
    $zip = [IO.Compression.ZipFile]::Open($Path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $Contents.Keys) {
            $stream = $zip.CreateEntry($name).Open()
            try { $bytes = [Text.Encoding]::UTF8.GetBytes($Contents[$name]); $stream.Write($bytes) } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
}
try {
    $archive = Join-Path $root 'tool.zip'
    Make-Zip $archive @{'wrapper/exiftool(-k).exe'='launcher';'wrapper/exiftool_files/perl.dll'='support';'LICENSE.txt'='notice'}
    $dependency = [pscustomobject]@{Version='fixture';Sha256=(Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant();Url='https://invalid.example';ChecksumSource='fixture'}
    $package = Join-Path $root 'valid'
    $null = New-Item -ItemType Directory -Path $package
    Install-PhotoArchiveExifTool -Dependency $dependency -PackagePath $package -ArchivePath $archive
    foreach ($name in @('exiftool.exe','exiftool_files/perl.dll','distribution/LICENSE.txt','distribution-provenance.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $package ('tools/exiftool/' + $name)))) { throw ('Missing preserved distribution file: ' + $name) }
    }
    Expect-Failure { Install-PhotoArchiveExifTool $dependency $package $archive } 'Bundled ExifTool destination already exists*'
    $bad = Join-Path $root 'bad.zip'; 'HTML, not a zip' | Set-Content $bad
    Expect-Failure { Install-PhotoArchiveExifTool $dependency (Join-Path $root 'bad-package') $bad } 'ExifTool archive checksum differs*'
    if (Test-Path (Join-Path $root 'bad-package')) { throw 'Checksum rejection created output.' }
    $evil = Join-Path $root 'evil.zip'
    Make-Zip $evil @{'exiftool(-k).exe'='launcher';'exiftool_files/perl.dll'='support';'../escape.txt'='unsafe'}
    $dependency.Sha256=(Get-FileHash $evil -Algorithm SHA256).Hash.ToLowerInvariant()
    Expect-Failure { Install-PhotoArchiveExifTool $dependency (Join-Path $root 'evil-package') $evil } 'Unsafe path/link*'
    if (Test-Path (Join-Path $root 'evil-package')) { throw 'Zip path rejection created output.' }
    if (Test-Path (Join-Path $root 'escape.txt')) { throw 'Zip escaped its destination.' }
    'External tool contracts passed: exact hashes, layout, preserved support/notices, overwrite refusal, HTML and traversal rejection.'
} finally {
    $absolute=(Resolve-Path -LiteralPath $root).ProviderPath
    $allowed=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if (-not $absolute.StartsWith($allowed + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe fixture cleanup.' }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
