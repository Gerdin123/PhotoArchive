#Requires -Version 7.0
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot '../packaging/Licenses.psm1') -Force
$repository=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$root=Join-Path $repository ('obj/license-contract-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $root
function Expect-Failure([scriptblock]$Action,[string]$Pattern) {
    try { $null=& $Action } catch { if ($_.Exception.Message -like $Pattern) { return }; throw }
    throw ('Expected failure: '+$Pattern)
}
try {
    $source=Join-Path $root 'source'; $target=Join-Path $root 'target'
    $null=New-Item -ItemType Directory -Path $source
    $bytes=[byte[]]@(239,187,191,65,13,10,66,10)
    [IO.File]::WriteAllBytes((Join-Path $source 'LICENSE.txt'),$bytes)
    'fixture notice' | Set-Content (Join-Path $source 'THIRD-PARTY-NOTICES.txt')
    'must not copy code' | Set-Content (Join-Path $source 'unrelated.cs')
    $copied=@(Copy-PhotoArchiveLegalFiles $source $target)
    if ($copied.Count -ne 2 -or (Test-Path (Join-Path $target 'unrelated.cs'))) { throw 'Unexpected legal file selection.' }
    if ([Convert]::ToHexString([IO.File]::ReadAllBytes((Join-Path $target 'LICENSE.txt'))) -ne [Convert]::ToHexString($bytes)) { throw 'License text bytes changed.' }
    Expect-Failure { Copy-PhotoArchiveLegalFiles $source $target } 'Duplicate license output*'
    Expect-Failure { Copy-PhotoArchiveLegalFiles $source (Join-Path $root 'unsafe') @('../outside.txt') } 'License path escapes*'
    $fakeRepo=Join-Path $root 'repository'; $catalog=Join-Path $fakeRepo 'eng/licenses'
    $null=New-Item -ItemType Directory -Path $catalog -Force
    'altered license' | Set-Content (Join-Path $catalog 'pinned.txt')
    @{SchemaVersion=1;Files=@(@{File='pinned.txt';Sha256=('0'*64)})} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $catalog 'upstream.json')
    Expect-Failure { Copy-PhotoArchiveLicenseBundle $fakeRepo (Join-Path $root 'payload') } 'Upstream license provenance/hash differs*'
    Expect-Failure { Copy-PhotoArchiveLicenseBundle $fakeRepo (Join-Path $root 'payload') } 'License output exists*'
    'License contracts passed: exact notice bytes, code exclusion, safe paths, pinned hashes and overwrite refusal.'
} finally {
    $absolute=(Resolve-Path -LiteralPath $root).ProviderPath
    $allowed=[IO.Path]::GetFullPath((Join-Path $repository 'obj')).TrimEnd('\')
    if (-not $absolute.StartsWith($allowed+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe license fixture cleanup.' }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
