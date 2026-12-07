#Requires -Version 7.0
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$repository=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $PSScriptRoot '../packaging/ExternalTools.psm1') -Force
$dependency=(Get-Content (Join-Path $repository 'eng/external-tools.json') -Raw | ConvertFrom-Json).ExifTool
$archive=Join-Path $repository ('artifacts/downloads/exiftool-'+$dependency.Version+'_64.zip')
$root=Join-Path $repository ('obj/exiftool-utf8-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $root
function Code-Fingerprint([byte[]]$Bytes) {
    $pe=[BitConverter]::ToInt32($Bytes,60)
    $count=[BitConverter]::ToUInt16($Bytes,$pe+6)
    $section=$pe+24+[BitConverter]::ToUInt16($Bytes,$pe+20)
    $sha=[Security.Cryptography.SHA256]::Create()
    try { for ($index=0;$index -lt $count;$index++) {
        $offset=$section+$index*40
        if (([BitConverter]::ToUInt32($Bytes,$offset+36) -band 0x20000000) -ne 0) {
            [Convert]::ToHexString($sha.ComputeHash($Bytes,[BitConverter]::ToInt32($Bytes,$offset+20),[BitConverter]::ToInt32($Bytes,$offset+16)))
        }
    } } finally { $sha.Dispose() }
}
try {
    $zip=[IO.Compression.ZipFile]::OpenRead($archive)
    $originalCode=@{}
    try { foreach ($relative in @('exiftool(-k).exe','exiftool_files/perl.exe')) {
        $entry=@($zip.Entries | Where-Object { $_.FullName.Replace('\','/').EndsWith($relative,[StringComparison]::Ordinal) })
        if ($entry.Count -ne 1) { throw 'Unexpected original executable layout.' }
        $stream=$entry[0].Open(); $memory=[IO.MemoryStream]::new()
        try { $stream.CopyTo($memory); $key=$relative.Replace('exiftool(-k).exe','exiftool.exe'); $originalCode[$key]=(Code-Fingerprint $memory.ToArray()) -join ',' } finally { $stream.Dispose();$memory.Dispose() }
    } } finally { $zip.Dispose() }
    $fingerprints=@()
    foreach ($name in @('ascii',('unicode '+[char]0x65e5+[char]0x672c+[char]0x8a9e))) {
        $package=Join-Path $root $name
        Install-PhotoArchiveExifTool $dependency $package $archive
        $tools=Join-Path $package 'tools/exiftool'
        $provenance=Get-Content (Join-Path $tools 'distribution-provenance.json') -Raw | ConvertFrom-Json
        if ($provenance.CompatibilityChanges.Count -ne 2) { throw 'Both executable manifests must be patched.' }
        foreach ($change in $provenance.CompatibilityChanges) {
            if ($change.OriginalSha256 -eq $change.PackagedSha256 -or $change.PackagedSha256 -ne (Get-FileHash (Join-Path $tools $change.File) -Algorithm SHA256).Hash) { throw 'Invalid compatibility provenance.' }
            if ($originalCode[$change.File] -ne ((Code-Fingerprint ([IO.File]::ReadAllBytes((Join-Path $tools $change.File)))) -join ',')) { throw 'Vendor executable code changed.' }
            $evidence=Join-Path $tools ('compatibility/'+[IO.Path]::GetFileNameWithoutExtension($change.File))
            foreach ($original in Get-ChildItem -LiteralPath $evidence -Filter '*.original.xml') {
                [xml]$old=Get-Content -LiteralPath $original.FullName -Raw
                [xml]$new=Get-Content -LiteralPath ($original.FullName.Replace('.original.xml','.utf8.xml')) -Raw
                $xpath='//*[local-name()="activeCodePage" and namespace-uri()="http://schemas.microsoft.com/SMI/2019/WindowsSettings"]'
                $pages=$new.SelectNodes($xpath)
                if ($pages.Count -ne 1 -or $pages[0].InnerText -ne 'UTF-8') { throw 'Missing UTF-8 process setting.' }
                $oldPages=$old.SelectNodes($xpath)
                if ($oldPages.Count) { $pages[0].InnerText=$oldPages[0].InnerText } else { $null=$pages[0].ParentNode.RemoveChild($pages[0]) }
                foreach ($element in @('windowsSettings','application')) {
                    $query='//*[local-name()="'+$element+'" and namespace-uri()="urn:schemas-microsoft-com:asm.v3"]'
                    if ($old.SelectNodes($query).Count -eq 0) { foreach ($added in @($new.SelectNodes($query))) { $null=$added.ParentNode.RemoveChild($added) } }
                }
                if ($old.DocumentElement.OuterXml -ne $new.DocumentElement.OuterXml) { throw 'Existing vendor manifest settings changed.' }
            }
        }
        $start=[Diagnostics.ProcessStartInfo]::new((Join-Path $tools 'exiftool.exe'))
        $start.UseShellExecute=$false; $start.CreateNoWindow=$true; $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
        $start.WorkingDirectory=Join-Path $env:SystemRoot 'System32'
        $start.Environment['LC_ALL']='C'; $start.Environment['LC_CTYPE']='C'; $start.Environment['LANG']='C'
        foreach ($argument in @('-config','','-ver')) { $start.ArgumentList.Add($argument) }
        $process=[Diagnostics.Process]::Start($start)
        try {
            $stdout=$process.StandardOutput.ReadToEndAsync(); $stderr=$process.StandardError.ReadToEndAsync()
            if (-not $process.WaitForExit(30000)) { $process.Kill($true); throw 'ExifTool timed out.' }
            if ($process.ExitCode -ne 0 -or $stdout.Result.Trim() -ne $dependency.Version -or $stderr.Result) { throw ('UTF-8 ExifTool launch failed: '+$stderr.Result) }
        } finally { $process.Dispose() }
        $fingerprints+=(@($provenance.CompatibilityChanges | ForEach-Object PackagedSha256) -join ',')
    }
    if ($fingerprints[0] -ne $fingerprints[1]) { throw 'Manifest patch output is not deterministic across destination paths.' }
    Import-Module (Join-Path $PSScriptRoot '../packaging/WindowsUtf8Manifest.psm1') -Force
    $signed=Join-Path $root 'signed.exe'
    Copy-Item -LiteralPath (Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe') -Destination $signed
    try { Set-PhotoArchiveUtf8Manifest $signed (Join-Path $root 'signed-evidence'); throw 'Signed vendor was modified.' } catch { if ($_.Exception.Message -notlike '*Do not modify a signed*') { throw } }
    'UTF-8 manifests passed: original/patched hashes, unchanged code/existing settings, deterministic resources, signed-file refusal, ASCII/Unicode launch from unrelated cwd.'
} finally {
    $absolute=(Resolve-Path -LiteralPath $root).ProviderPath
    $allowed=[IO.Path]::GetFullPath((Join-Path $repository 'obj')).TrimEnd('\')
    if (-not $absolute.StartsWith($allowed+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe UTF-8 fixture cleanup.' }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
