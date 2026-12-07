#Requires -Version 7.0
[CmdletBinding()]
param([string]$OutputDirectory, [string]$PreparedDirectory)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw 'Installed update verification requires Windows.' }
$repository = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'packaging/Release.Common.psm1') -Force
$settings = Get-PhotoArchiveReleaseSettings $repository
if ($settings.Version -notmatch '^(\d+\.\d+\.\d+)-beta\.(\d+)$') { throw 'Use an explicitly numbered beta for local installed-update verification.' }
$nextVersion = $Matches[1] + '-beta.' + (1 + [int]$Matches[2])
$registrationPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + $settings.PackageId
$existing = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registrationPath)
if ($existing) { $existing.Dispose(); throw 'An installation already exists for this account. Use a disposable Windows environment rather than replacing it.' }
$shortcutPaths = @([Environment]::GetFolderPath('DesktopDirectory'), [Environment]::GetFolderPath('Programs')) | ForEach-Object { Join-Path $_ ($settings.Product + '.lnk') }
foreach ($shortcut in $shortcutPaths) { if (Test-Path -LiteralPath $shortcut) { throw 'An existing PhotoArchive shortcut must not be overwritten by a test install.' } }
if (-not $OutputDirectory) { $OutputDirectory = 'artifacts/releases/installed-update-' + [Guid]::NewGuid().ToString('N') }
$output = Resolve-PhotoArchiveArtifactDirectory $repository $OutputDirectory
$null = New-Item -ItemType Directory -Path $output
$work = Join-Path $repository ('obj/installed-update-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $work
$installed = Join-Path $work 'program'
$data = Join-Path $work 'user-data'
$null = New-Item -ItemType Directory -Path $data
$logDirectory = Join-Path $output 'verification'
$null = New-Item -ItemType Directory -Path $logDirectory
$restores = @()
$installationAttempted = $false
$passed = $false

function Invoke-TestProcess([string]$Executable, [string[]]$Arguments, [string]$Label, [int]$ExpectedCode = 0) {
    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    $start.UseShellExecute=$false; $start.CreateNoWindow=$true; $start.WindowStyle='Hidden'; $start.WorkingDirectory=$repository
    $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
    $start.Environment['LC_ALL']='C'; $start.Environment['LC_CTYPE']='C'; $start.Environment['LANG']='C'
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout=$process.StandardOutput.ReadToEndAsync(); $stderr=$process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(120000)) { $process.Kill($true); $process.WaitForExit(); throw ($Label + ' timed out.') }
        $text = if ($stdout.Wait(5000) -and $stderr.Wait(5000)) { $stdout.Result + $stderr.Result } else { 'Child process retained a diagnostic pipe; the durable result is checked separately.' }
        $text | Set-Content -LiteralPath (Join-Path $logDirectory ($Label + '.log'))
        if ($process.ExitCode -ne $ExpectedCode) { throw ($Label + ' returned ' + $process.ExitCode + ': ' + $text) }
    } finally { $process.Dispose() }
}

function Set-TestVersion([string]$Relative, [string]$Pattern) {
    $path=Join-Path $repository $Relative
    $original=[IO.File]::ReadAllBytes($path)
    $text=[Text.Encoding]::UTF8.GetString($original)
    $expression=[regex]::new($Pattern)
    if ($expression.Matches($text).Count -ne 1) { throw ('Cannot identify the version in ' + $Relative) }
    $changed=$expression.Replace($text, { param($match) $match.Groups[1].Value + $nextVersion + $match.Groups[2].Value })
    $temporary=[Text.Encoding]::UTF8.GetBytes($changed)
    [IO.File]::WriteAllBytes((Join-Path $work ([IO.Path]::GetFileName($Relative) + '.restore')), $original)
    [IO.File]::WriteAllBytes($path, $temporary)
    [pscustomobject]@{Path=$path;Original=$original;Temporary=$temporary}
}

function Restore-TestVersions {
    foreach ($entry in $restores) {
        $current=[IO.File]::ReadAllBytes($entry.Path)
        $currentHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($current))
        $expectedHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($entry.Temporary))
        $originalHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($entry.Original))
        if ($currentHash -eq $expectedHash) { [IO.File]::WriteAllBytes($entry.Path,$entry.Original) }
        elseif ($currentHash -ne $originalHash) { throw ('Version source changed outside verification; preserved it. Original recovery bytes are in ' + $work) }
    }
}

function Get-FixtureHashes {
    @(Get-ChildItem -LiteralPath $data -File -Recurse | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{Path=[IO.Path]::GetRelativePath($data,$_.FullName);Sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
    })
}

try {
    if ($PreparedDirectory) {
        $prepared=(Resolve-Path -LiteralPath $PreparedDirectory).ProviderPath
        $firstPackage=Join-Path $prepared 'beta-before/win-x64'; $firstSetup=Join-Path $prepared 'beta-before/setup'
        $secondPackage=Join-Path $prepared 'beta-after/win-x64'; $secondSetup=Join-Path $prepared 'beta-after/setup'
        foreach ($pair in @(@($firstPackage,$settings.Version),@($secondPackage,$nextVersion))) {
            $payload=Test-PhotoArchiveProductionPayload -PackagePath $pair[0] -AllowDirty
            if ($payload.Version -ne $pair[1]) { throw 'Prepared production version differs.' }
        }
        foreach ($setup in @($firstSetup,$secondSetup)) {
            $manifest=Get-Content -LiteralPath (Join-Path $setup 'installer-manifest.json') -Raw | ConvertFrom-Json
            foreach ($file in $manifest.Files) {
                $candidate=Join-Path $setup $file.Path
                if ((Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -ne $file.Sha256) { throw 'Prepared installer hash differs.' }
            }
        }
    } else {
    $firstPackage=Join-Path $output 'beta-before/win-x64'; $firstSetup=Join-Path $output 'beta-before/setup'
    & (Join-Path $PSScriptRoot 'publish-windows-release.ps1') -OutputDirectory $firstPackage -AllowDirty *> (Join-Path $logDirectory 'publish-before.log')
    & (Join-Path $PSScriptRoot 'package-windows-installer.ps1') -PackagePath $firstPackage -OutputDirectory $firstSetup -AllowDirty *> (Join-Path $logDirectory 'pack-before.log')
    try {
        $restores += Set-TestVersion 'eng/Version.props' '(?s)(<Version>)[^<]+(</Version>)'
        $restores += Set-TestVersion 'src/PhotoArchive.Preprocessor/Cargo.toml' '(?m)(^version\s*=\s*")[^"]+(")'
        $restores += Set-TestVersion 'src/PhotoArchive.Preprocessor/Cargo.lock' '(?m)(^name = "photoarchive-preprocessor"\r?\nversion = ")[^"]+(")'
        $secondPackage=Join-Path $output 'beta-after/win-x64'; $secondSetup=Join-Path $output 'beta-after/setup'
        & (Join-Path $PSScriptRoot 'publish-windows-release.ps1') -OutputDirectory $secondPackage -AllowDirty *> (Join-Path $logDirectory 'publish-after.log')
        & (Join-Path $PSScriptRoot 'package-windows-installer.ps1') -PackagePath $secondPackage -OutputDirectory $secondSetup -AllowDirty *> (Join-Path $logDirectory 'pack-after.log')
    } finally { Restore-TestVersions }
    }
    $installationAttempted=$true
    Invoke-TestProcess (Join-Path $firstSetup 'PhotoArchive-Setup.exe') @('--silent','--installto',$installed,'--log',(Join-Path $logDirectory 'setup-native.log')) 'install-before'
    $application=Join-Path $installed 'current/PhotoArchive.App.exe'
    if (-not (Test-Path -LiteralPath $application)) { throw 'Installed application is missing.' }
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $installed 'current/PhotoArchive.App.dll')).ProductVersion.Split('+')[0] -ne $settings.Version) { throw 'Installed initial version differs.' }
    $registration=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registrationPath)
    if (-not $registration) { throw 'Installed program has no uninstall registration.' }
    try {
        if ($registration.GetValue('Publisher') -ne $settings.Publisher) { throw 'Unexpected installer publisher.' }
        if ([string]$registration.GetValue('DisplayName') -notlike ($settings.Product + '*')) { throw 'Unexpected installed display name.' }
    } finally { $registration.Dispose() }
    $shell=New-Object -ComObject WScript.Shell
    foreach ($shortcut in $shortcutPaths) {
        if (-not (Test-Path -LiteralPath $shortcut)) { throw ('Installed shortcut is missing: ' + $shortcut) }
        $link=$shell.CreateShortcut($shortcut)
        if (-not $link.TargetPath.StartsWith($installed + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Shortcut does not target the owned installation.' }
        if (-not $link.IconLocation) { throw 'Installed shortcut has no icon.' }
    }
    $fixtureInput=Join-Path $data 'originals'; $fixtureArchive=Join-Path $data 'archive'; $fixtureDatabase=Join-Path $data 'archive.db'
    $null=New-Item -ItemType Directory -Path $fixtureInput
    Copy-Item -LiteralPath (Join-Path $repository 'tests/PhotoArchive.IntegrationTests/Fixtures/inspection-red.heic') -Destination (Join-Path $fixtureInput '20070414-fixture.heif')
    '{"language":"sv","fixture":"retained user settings"}' | Set-Content -LiteralPath (Join-Path $data 'settings.json')
    Invoke-TestProcess (Join-Path $installed 'current/PhotoArchive.Cli.exe') @('--input',$fixtureInput,'--output',$fixtureArchive,'--execute','--db',$fixtureDatabase) 'fixture-preprocess'
    $before=@(Get-FixtureHashes)
    $updateReport=Join-Path $work 'updated-version.json'
    $lease=[IO.File]::Open((Join-Path $installed '.photoarchive-operations.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    try {
        Invoke-TestProcess $application @('--verify-local-update',$secondSetup,$updateReport,$nextVersion) 'defer-active-work' 1
        Invoke-TestProcess $application @('--verify-local-update',$secondSetup,$updateReport,$nextVersion) 'defer-cached-at-startup' 1
        if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $installed 'current/PhotoArchive.App.dll')).ProductVersion.Split('+')[0] -ne $settings.Version) { throw 'An update bypassed the active-work lease.' }
    } finally { $lease.Dispose() }
    Invoke-TestProcess $application @('--verify-local-update',$secondSetup,$updateReport,$nextVersion) 'apply-update'
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(90)
    $result=$null
    while ($null -eq $result) {
        if ([DateTimeOffset]::UtcNow -gt $deadline) { throw 'Restart did not write the installed-update result.' }
        if (Test-Path -LiteralPath $updateReport) {
            try { $result=Get-Content -LiteralPath $updateReport -Raw | ConvertFrom-Json }
            catch [IO.IOException] { }
        }
        Start-Sleep -Milliseconds 100
    }
    if (-not $result.Success -or $result.Version -ne $nextVersion -or $result.BeforeVersion -ne $settings.Version) { throw 'Unexpected installed-update result.' }
    if (($before | ConvertTo-Json -Compress) -ne (@(Get-FixtureHashes) | ConvertTo-Json -Compress)) { throw 'Updating changed user-data fixture files.' }
    & (Join-Path $PSScriptRoot 'verify-windows-package.ps1') -PackagePath (Join-Path $installed 'current') -ExpectedVersion $nextVersion -VerifyBundledDependencies -ExpectedExifToolVersion '13.66' *> (Join-Path $logDirectory 'installed-package-smoke.log')
    Copy-Item -LiteralPath $updateReport -Destination (Join-Path $logDirectory 'updated-version.json')
    Copy-Item -LiteralPath ($updateReport + '.prepared.json') -Destination (Join-Path $logDirectory 'prepared-update.json')
    $passed=$true
} finally {
    Restore-TestVersions
    if ($installationAttempted) {
        $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registrationPath)
        $hasRegistration=$null -ne $key
        try {
            if ($key) {
                $command=[string]$key.GetValue('QuietUninstallString')
                if (-not $command) { $command=[string]$key.GetValue('UninstallString') }
                $updater=Join-Path $installed 'Update.exe'
                $quoted='"' + $updater + '"'
                if ($command.StartsWith($quoted,[StringComparison]::OrdinalIgnoreCase)) { $tail=$command.Substring($quoted.Length).Trim() }
                elseif ($command.StartsWith($updater,[StringComparison]::OrdinalIgnoreCase)) { $tail=$command.Substring($updater.Length).Trim() }
                else { throw 'The installation registration no longer points at the owned test directory; preserved it.' }
                $uninstallArguments=@($tail.Split(' ',[StringSplitOptions]::RemoveEmptyEntries))
                if (@($uninstallArguments | Where-Object { $_ -notmatch '^[A-Za-z0-9_-]+$' }).Count -ne 0) { throw 'Unexpected uninstall arguments; preserved the test install.' }
                if ($uninstallArguments -notcontains '--silent' -and $uninstallArguments -notcontains '-s') { $uninstallArguments += '--silent' }
            }
        } finally { if ($key) { $key.Dispose() } }
        if ($hasRegistration) { Invoke-TestProcess $updater $uninstallArguments 'uninstall-owned-test' }
    }
    if ($passed) {
        if (($before | ConvertTo-Json -Compress) -ne (@(Get-FixtureHashes) | ConvertTo-Json -Compress)) { throw 'Uninstall changed user-data fixture files.' }
        $remaining=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registrationPath)
        if ($remaining) { $remaining.Dispose(); throw 'Uninstall registration was retained.' }
        foreach ($shortcut in $shortcutPaths) { if (Test-Path -LiteralPath $shortcut) { throw 'Uninstall retained an installed shortcut.' } }
        [ordered]@{BeforeVersion=$settings.Version;AfterVersion=$nextVersion;InstalledUpdateAndRestart=$true;ActiveWorkDeferred=$true;CachedStartupDeferred=$true;ShortcutsAndRegistration=$true;UninstallPreservedData=$true;FixtureFiles=$before;NativePackageSmoke=$true;SourceVersionsRestored=$true;CleanMachine=$false} |
            ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $logDirectory 'installed-update-summary.json')
        $absolute=(Resolve-Path -LiteralPath $work).ProviderPath
        $allowed=[IO.Path]::GetFullPath((Join-Path $repository 'obj')).TrimEnd([IO.Path]::DirectorySeparatorChar)
        if (-not $absolute.StartsWith($allowed + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe installed verification cleanup.' }
        Remove-Item -LiteralPath $absolute -Recurse -Force
    }
}
Write-Output "Installed update verification passed. Evidence: $logDirectory"
