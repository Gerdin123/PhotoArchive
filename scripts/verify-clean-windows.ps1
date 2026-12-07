#Requires -Version 5.1
[CmdletBinding()]
param([switch]$AllowDeveloperMachine,[switch]$SkipManualChecks)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if ($env:OS -ne 'Windows_NT' -or [IntPtr]::Size -ne 8) { throw 'Run this kit in 64-bit Windows PowerShell on Windows x64.' }
$kit=$PSScriptRoot
$manifest=Get-Content -LiteralPath (Join-Path $kit 'kit-manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.SchemaVersion -ne 1) { throw 'Unsupported kit schema.' }
foreach ($file in $manifest.Files) {
    if ($file.Path -notmatch '^[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)*$' -or $file.Path.Split('/') -contains '..') { throw 'Unsafe kit path.' }
    $path=Join-Path $kit $file.Path
    if ((Get-Item -LiteralPath $path).Length -ne $file.Bytes -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.Sha256) { throw ('Kit file changed: '+$file.Path) }
}
$tools=@('dotnet','rustc','cargo','exiftool','vpk' | Where-Object { Get-Command $_ -CommandType Application -ErrorAction SilentlyContinue })
$sdks=Join-Path $env:ProgramFiles 'dotnet/sdk'
if (($tools.Count -gt 0 -or (Test-Path -LiteralPath $sdks)) -and -not $AllowDeveloperMachine) { throw 'Developer tools were found. Use a clean Windows account/VM; -AllowDeveloperMachine labels a rehearsal only.' }
$registrationPath='Software\Microsoft\Windows\CurrentVersion\Uninstall\PhotoArchive.Desktop'
$existing=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registrationPath)
if ($existing) { $existing.Dispose(); throw 'An existing PhotoArchive installation must not be replaced by this kit.' }
$shortcuts=@([Environment]::GetFolderPath('DesktopDirectory'),[Environment]::GetFolderPath('Programs')) | ForEach-Object { Join-Path $_ 'PhotoArchive.lnk' }
foreach ($shortcut in $shortcuts) { if (Test-Path -LiteralPath $shortcut) { throw 'An existing PhotoArchive shortcut must not be replaced.' } }
$work=Join-Path $kit ('runs/test-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $work
$installed=Join-Path $work 'program'; $data=Join-Path $work 'user-data'; $null=New-Item -ItemType Directory -Path $data
$oldPath=$env:PATH
$env:PATH=Join-Path $env:SystemRoot 'System32'
$env:LC_ALL='C'; $env:LC_CTYPE='C'; $env:LANG='C'
$installationAttempted=$false
$manual=$false
$firstManual=$false
$realSettings=@()
$settingsDirectory=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PhotoArchive'

function Quote-Argument([string]$Value) {
    # Windows argv escaping; no shell is used. Retain Unicode, quotes and trailing slashes.
    '"'+[regex]::Replace([regex]::Replace($Value,'(\\*)"','$1$1\"'),'(\\+)$','$1$1')+'"'
}
function Invoke-Diagnostic([string]$Executable,[string[]]$Arguments,[string]$Name,[int]$ExpectedCode=0) {
    $start=New-Object Diagnostics.ProcessStartInfo
    $start.FileName=$Executable; $start.UseShellExecute=$false; $start.CreateNoWindow=$true; $start.WindowStyle='Hidden'
    $start.WorkingDirectory=$data; $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
    $start.StandardOutputEncoding=[Text.Encoding]::UTF8; $start.StandardErrorEncoding=[Text.Encoding]::UTF8
    $start.Arguments=($Arguments | ForEach-Object { Quote-Argument $_ }) -join ' '
    $process=[Diagnostics.Process]::Start($start)
    try {
        $stdout=$process.StandardOutput.ReadToEndAsync(); $stderr=$process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(120000)) { $process.Kill(); $process.WaitForExit(); throw ($Name+' timed out.') }
        $output=if ($stdout.Wait(5000) -and $stderr.Wait(5000)) { $stdout.Result+$stderr.Result } else { 'Restart inherited a pipe; durable report checked separately.' }
        [IO.File]::WriteAllText((Join-Path $work ($Name+'.log')),$output)
        if ($process.ExitCode -ne $ExpectedCode) { throw ($Name+' failed: '+$output) }
        $output
    } finally { $process.Dispose() }
}
function Get-FixtureHashes {
    $prefix=$data.TrimEnd('\')+'\'
    @(Get-ChildItem -LiteralPath $data -File -Recurse | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{Path=$_.FullName.Substring($prefix.Length);Sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
    })
}
function Assert-Fixtures {
    if ((Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash -ne $originalHash) { throw 'An original fixture changed.' }
    if (($beforeHashes | ConvertTo-Json -Compress) -ne (@(Get-FixtureHashes) | ConvertTo-Json -Compress)) { throw 'User-data fixture hashes changed.' }
    foreach ($entry in $realSettings) { if ((Get-FileHash -LiteralPath $entry.Path -Algorithm SHA256).Hash -ne $entry.Sha256) { throw 'Uninstall/reinstall changed actual application settings.' } }
}
function Assert-Version([string]$Version) {
    $file=Join-Path $installed 'current/PhotoArchive.App.dll'
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($file).ProductVersion.Split('+')[0] -ne $Version) { throw 'Installed assembly version differs.' }
}
function Remove-OwnedInstallation {
    $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registrationPath)
    if (-not $key) { return }
    try {
        $command=[string]$key.GetValue('QuietUninstallString'); if (-not $command) { $command=[string]$key.GetValue('UninstallString') }
        $updater=Join-Path $installed 'Update.exe'; $quoted='"'+$updater+'"'
        if ($command.StartsWith($quoted,[StringComparison]::OrdinalIgnoreCase)) { $tail=$command.Substring($quoted.Length).Trim() }
        elseif ($command.StartsWith($updater,[StringComparison]::OrdinalIgnoreCase)) { $tail=$command.Substring($updater.Length).Trim() }
        else { throw 'Registration changed to an unowned installation; preserved it.' }
        $arguments=@($tail.Split(' ',[StringSplitOptions]::RemoveEmptyEntries))
        if (@($arguments | Where-Object { $_ -notmatch '^[A-Za-z0-9_-]+$' }).Count) { throw 'Unexpected uninstall arguments; preserved installation.' }
        if ($arguments -notcontains '--silent' -and $arguments -notcontains '-s') { $arguments+='--silent' }
    } finally { $key.Dispose() }
    $null=Invoke-Diagnostic $updater $arguments ('uninstall-'+[Guid]::NewGuid().ToString('N'))
    $remaining=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registrationPath)
    if ($remaining) { $remaining.Dispose(); throw 'Uninstall registration was retained.' }
    foreach ($shortcut in $shortcuts) { if (Test-Path -LiteralPath $shortcut) { throw 'Uninstall retained a shortcut.' } }
}

try {
    $installationAttempted=$true
    $null=Invoke-Diagnostic (Join-Path $kit 'install-before.exe') @('--silent','--installto',$installed) 'install-before'
    Assert-Version $manifest.BeforeVersion
    foreach ($shortcut in $shortcuts) { if (-not (Test-Path -LiteralPath $shortcut)) { throw 'Installed shortcut missing.' } }
    $fixtureInput=Join-Path $data 'originals'; $archive=Join-Path $data 'archive'; $database=Join-Path $data 'archive.db'
    $null=New-Item -ItemType Directory -Path $fixtureInput
    $original=Join-Path $fixtureInput '20070414-fixture.heif'
    Copy-Item -LiteralPath (Join-Path $kit 'fixtures/inspection.heic') -Destination $original
    $originalHash=(Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash
    '{"language":"sv","fixture":"retained settings"}' | Set-Content -LiteralPath (Join-Path $data 'settings.json')
    $cli=Join-Path $installed 'current/PhotoArchive.Cli.exe'; $app=Join-Path $installed 'current/PhotoArchive.App.exe'
    $null=Invoke-Diagnostic $cli @('--input',$fixtureInput,'--output',$archive,'--execute','--db',$database) 'fixture-preprocess'
    if ((Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash -ne $originalHash) { throw 'C# CLI changed an original fixture.' }
    if (-not $SkipManualChecks) {
        $start=New-Object Diagnostics.ProcessStartInfo; $start.FileName=$app; $start.UseShellExecute=$false; $start.Arguments='--db '+(Quote-Argument $database)
        $gui=[Diagnostics.Process]::Start($start)
        Write-Host ('First install: open the fixture database '+$database)
        Write-Host 'Check launch/icon/About and English/Swedish switching; save a language preference. Close PhotoArchive when done.'
        $answer=Read-Host 'Did the first-install checks pass? Type PASS or FAIL'
        if ($answer -cne 'PASS') { throw 'First-install GUI checks were not confirmed.' }
        if (-not $gui.WaitForExit(30000)) { throw 'Close the GUI before update verification.' }
        $gui.Dispose(); $firstManual=$true
        if ((Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash -ne $originalHash) { throw 'First-install review changed an original fixture.' }
        foreach ($name in @('settings.json','settings.json.bak')) { $path=Join-Path $settingsDirectory $name; if (Test-Path -LiteralPath $path) { $realSettings+=[pscustomobject]@{Path=$path;Sha256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash} } }
    }
    $beforeHashes=@(Get-FixtureHashes)
    $report=Join-Path $work 'updated-version.json'
    $badFeed=Join-Path $work 'corrupt-feed'; $null=New-Item -ItemType Directory -Path $badFeed
    Copy-Item -LiteralPath (Join-Path $kit ('feed/'+$manifest.UpdateFeed)) -Destination $badFeed
    [IO.File]::WriteAllText((Join-Path $badFeed $manifest.UpdatePackage),'corrupt fixture package')
    $lease=[IO.File]::Open((Join-Path $installed '.photoarchive-operations.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    try {
        $failure=Invoke-Diagnostic $app @('--verify-local-update',$badFeed,$report,$manifest.AfterVersion) 'corrupt-download' 1
        if ($failure -notmatch '(?i)checksum|hash|size|download') { throw 'Corrupt package did not fail during verification/download.' }
        foreach ($label in @('active-work-deferred','cached-startup-deferred')) {
            $failure=Invoke-Diagnostic $app @('--verify-local-update',(Join-Path $kit 'feed'),$report,$manifest.AfterVersion) $label 1
            if ($failure -notlike '*Archive work is active*') { throw 'Expected active-work defer was not observed.' }
        }
        Assert-Version $manifest.BeforeVersion
    } finally { $lease.Dispose() }
    $null=Invoke-Diagnostic $app @('--verify-local-update',(Join-Path $kit 'feed'),$report,$manifest.AfterVersion) 'apply-update'
    $deadline=[DateTime]::UtcNow.AddSeconds(90); $result=$null
    while ($null -eq $result) {
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Restart report timed out.' }
        if (Test-Path -LiteralPath $report) { try { $result=Get-Content -LiteralPath $report -Raw -Encoding UTF8 | ConvertFrom-Json } catch [IO.IOException] { } }
        Start-Sleep -Milliseconds 100
    }
    if (-not $result.Success -or $result.Version -ne $manifest.AfterVersion -or $result.BeforeVersion -ne $manifest.BeforeVersion) { throw 'Unexpected restarted identity.' }
    Assert-Version $manifest.AfterVersion
    Assert-Fixtures
    $app=Join-Path $installed 'current/PhotoArchive.App.exe'
    $workflow=Invoke-Diagnostic $app @('--verify-workflows',(Join-Path $work 'workflows')) 'native-workflows'
    if (-not ($workflow | ConvertFrom-Json).Success) { throw 'Native workflow checks failed.' }
    foreach ($ext in @('mp4','avi')) {
        $runtime=Invoke-Diagnostic $app @('--verify-runtime',(Join-Path $kit ('fixtures/playback.'+$ext))) ('runtime-'+$ext) | ConvertFrom-Json
        if (-not $runtime.Success -or -not $runtime.VideoDecoded -or $runtime.AudioTracks -lt 1 -or $runtime.ExifTool -ne '13.66') { throw 'Native media checks failed.' }
    }
    $rustArchive=Join-Path $work 'rust-archive'; $preview=Join-Path $rustArchive 'Manifests/preprocessing-preview.json'; $executed=Join-Path $rustArchive 'Manifests/preprocessing-executed.json'
    $rust=Join-Path $installed 'current/Rust-preprocessor.exe'
    $null=Invoke-Diagnostic $rust @('--input',$fixtureInput,'--output',$rustArchive,'--manifest',$preview) 'rust-preview'
    $null=Invoke-Diagnostic $rust @('--input',$fixtureInput,'--output',$rustArchive,'--manifest',$executed,'--execute','--approved-plan',$preview) 'rust-execute'
    $plan=Get-Content -LiteralPath $executed -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($plan.AppVersion -ne $manifest.AfterVersion -or -not $plan.ExecutionCompleted -or $plan.Files[0].ThumbnailStatus -ne 'Generated') { throw 'Rust/native HEIF checks failed.' }
    if ((Get-FileHash -LiteralPath $plan.Files[0].PlannedDestination -Algorithm SHA256).Hash -ne $originalHash) { throw 'Rust archive copy hash differs.' }
    if (-not $SkipManualChecks) {
        $start=New-Object Diagnostics.ProcessStartInfo; $start.FileName=$app; $start.UseShellExecute=$false; $start.Arguments='--db '+(Quote-Argument $database)
        $gui=[Diagnostics.Process]::Start($start)
        Write-Host 'After update: check retained language/archive selection, new About version, image zoom, video/audio and offline review. Close PhotoArchive when done.'
        $answer=Read-Host 'Did all manual checks pass? Type PASS or FAIL'
        if ($answer -cne 'PASS') { throw 'Manual GUI checks were not confirmed.' }
        if (-not $gui.WaitForExit(30000)) { throw 'Close the GUI before uninstall verification.' }
        $gui.Dispose(); $manual=$true
        if ((Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash -ne $originalHash) { throw 'Manual review changed an original fixture.' }
        # Manual review may intentionally update the disposable database/settings.
        $beforeHashes=@(Get-FixtureHashes)
        $realSettings=@()
        foreach ($name in @('settings.json','settings.json.bak')) { $path=Join-Path $settingsDirectory $name; if (Test-Path -LiteralPath $path) { $realSettings+=[pscustomobject]@{Path=$path;Sha256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash} } }
    }
    Remove-OwnedInstallation
    Assert-Fixtures
    $null=Invoke-Diagnostic (Join-Path $kit 'install-after.exe') @('--silent','--installto',$installed) 'reinstall-after'
    Assert-Version $manifest.AfterVersion
    Assert-Fixtures
    Remove-OwnedInstallation
    Assert-Fixtures
    [ordered]@{Success=$true;BeforeVersion=$manifest.BeforeVersion;AfterVersion=$manifest.AfterVersion;DeveloperRehearsal=[bool]$AllowDeveloperMachine;
        CleanEnvironmentClaim=(-not $AllowDeveloperMachine -and $tools.Count -eq 0);DetectedTools=$tools;Windows=[Environment]::OSVersion.VersionString;
        PowerShell=$PSVersionTable.PSVersion.ToString();RestrictedPath=$true;CorruptDownloadRejected=$true;ActiveWorkDeferred=$true;CachedStartupDeferred=$true;
        NativeWorkflows=$true;NativeMp4Avi=$true;RustHeif=$true;UpdateRestart=$true;Reinstall=$true;UninstallPreservedData=$true;
        ManualFirstInstallConfirmed=$firstManual;ManualGuiConfirmed=$manual;ActualSettingsFilesChecked=$realSettings.Count;FixtureHashes=$beforeHashes;PublicGitHubFeedVerified=$false;ForcedProcessInterruptionVerified=$false} |
        ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $work 'result.json') -Encoding UTF8
    Write-Output ('Verification passed; retain results: '+$work)
} finally {
    try { if ($installationAttempted) { Remove-OwnedInstallation } } finally { $env:PATH=$oldPath }
}
