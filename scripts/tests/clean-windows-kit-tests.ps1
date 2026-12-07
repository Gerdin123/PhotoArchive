#Requires -Version 7.0
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$repository=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$root=Join-Path $repository ('obj/clean-kit-contract-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $root
try {
    $runner=Join-Path $root 'verify-clean-windows.ps1'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../verify-clean-windows.ps1') -Destination $runner
    'fixture' | Set-Content -LiteralPath (Join-Path $root 'fixture.bin')
    foreach ($case in @('schema','hash','path')) {
        $manifest=@{SchemaVersion=1;Files=@(@{Path='fixture.bin';Bytes=(Get-Item (Join-Path $root 'fixture.bin')).Length;Sha256=('0'*64)})}
        $pattern=switch ($case) { 'schema' { $manifest.SchemaVersion=99; 'Unsupported kit schema' }; 'hash' { 'Kit file changed' }; 'path' { $manifest.Files[0].Path='../outside.exe'; 'Unsafe kit path' } }
        $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'kit-manifest.json')
        $start=[Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'))
        $start.UseShellExecute=$false; $start.CreateNoWindow=$true; $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
        # Process.Start bypasses PowerShell 7's native WindowsPowerShell module-path adjustment.
        $start.Environment['PSModulePath']=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/Modules'
        foreach ($argument in @('-NoProfile','-File',$runner)) { $start.ArgumentList.Add($argument) }
        $process=[Diagnostics.Process]::Start($start)
        try {
            $stdout=$process.StandardOutput.ReadToEndAsync(); $stderr=$process.StandardError.ReadToEndAsync()
            if (-not $process.WaitForExit(30000)) { $process.Kill($true); throw 'Preflight timed out.' }
            if ($process.ExitCode -eq 0 -or ($stdout.Result+$stderr.Result) -notlike ('*'+$pattern+'*')) { throw ('Kit preflight failed to refuse '+$case+': '+$stdout.Result+$stderr.Result) }
        } finally { $process.Dispose() }
        if (Test-Path -LiteralPath (Join-Path $root 'runs')) { throw 'Preflight created an installation run before validating the kit.' }
    }
    'Clean kit preflight passed under PowerShell 5.1: schema, changed hashes and path traversal refused before installation.'
} finally {
    $absolute=(Resolve-Path -LiteralPath $root).ProviderPath
    $allowed=[IO.Path]::GetFullPath((Join-Path $repository 'obj')).TrimEnd('\')
    if (-not $absolute.StartsWith($allowed+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe clean-kit fixture cleanup.' }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
