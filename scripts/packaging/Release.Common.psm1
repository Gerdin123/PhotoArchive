Set-StrictMode -Version Latest

function Get-PhotoArchiveReleaseSettings {
    param([Parameter(Mandatory)][string]$RepositoryPath)
    [xml]$properties = Get-Content -LiteralPath (Join-Path $RepositoryPath 'eng/Version.props') -Raw
    $values = $properties.Project.PropertyGroup
    $product = [string]$values.Product
    $publisher = [string]$values.Company
    if ([string]::IsNullOrWhiteSpace($product) -or [string]::IsNullOrWhiteSpace($publisher)) {
        throw 'Product and Company must identify the release.'
    }
    $packageId = [string]$values.PhotoArchivePackageId
    $dataDirectory = [string]$values.PhotoArchiveDataDirectoryName
    if ($packageId -ne 'PhotoArchive.Desktop' -or $dataDirectory -ne 'PhotoArchive') {
        throw 'Preserve the stable PhotoArchive.Desktop package identity and separate PhotoArchive data directory.'
    }
    $version = [string]$values.Version
    if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$') {
        throw 'Release version must be SemVer without build metadata or path characters.'
    }
    $semantic = [System.Management.Automation.SemanticVersion]::Parse($version)
    if (@($semantic.Major, $semantic.Minor, $semantic.Patch | Where-Object { $_ -gt 65534 }).Count -ne 0) {
        throw 'Release version components must fit Windows assembly/file versions.'
    }
    $assembly = '{0}.{1}.{2}.0' -f $semantic.Major, $semantic.Minor, $semantic.Patch
    if ($values.AssemblyVersion -ne $assembly -or $values.FileVersion -ne $assembly) {
        throw 'AssemblyVersion and FileVersion must match the release numeric version.'
    }
    $cargo = Get-Content -LiteralPath (Join-Path $RepositoryPath 'src/PhotoArchive.Preprocessor/Cargo.toml') -Raw
    $package = [regex]::Match($cargo, '(?ms)^\[package\]\s*(.*?)(?=^\[|\z)').Groups[1].Value
    $rustVersion = [regex]::Match($package, '(?m)^version\s*=\s*"([^"]+)"').Groups[1].Value
    if ($rustVersion -ne $version) { throw 'Cargo package version must match eng/Version.props.' }
    $tools = Get-Content -LiteralPath (Join-Path $RepositoryPath '.config/dotnet-tools.json') -Raw | ConvertFrom-Json
    if ($tools.tools.vpk.version -notmatch '^\d+\.\d+\.\d+$') { throw 'Pin a stable, exact vpk tool version.' }
    [xml]$app = Get-Content -LiteralPath (Join-Path $RepositoryPath 'src/PhotoArchive.App/PhotoArchive.App.csproj') -Raw
    $sdk = @($app.SelectNodes('/Project/ItemGroup/PackageReference[@Include="Velopack"]'))
    if ($sdk.Count -ne 1 -or $sdk[0].GetAttribute('Version') -ne $tools.tools.vpk.version) { throw 'Pin the Velopack SDK to the same exact version as vpk.' }
    $updateRepository = [uri][string]$values.PhotoArchiveUpdateRepositoryUrl
    if (-not $updateRepository.IsAbsoluteUri -or $updateRepository.Scheme -ne 'https' -or $updateRepository.Host -ne 'github.com' -or
        $updateRepository.UserInfo -or $updateRepository.Query -or $updateRepository.Fragment -or $updateRepository.AbsolutePath -notmatch '^/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/?$') {
        throw 'Use an HTTPS public GitHub repository URL without credentials, query or fragment.'
    }
    $channel = if ($version.Contains('-')) { 'win-x64-beta' } else { 'win-x64-stable' }
    [pscustomobject]@{Version=$version; AssemblyVersion=$assembly; Product=$product; Publisher=$publisher; PackageId=$packageId; UserDataDirectoryName=$dataDirectory; PackagingToolVersion=$tools.tools.vpk.version; UpdateRepository=$updateRepository.AbsoluteUri.TrimEnd('/'); Channel=$channel}
}

function Test-PhotoArchiveProductionPayload {
    param([Parameter(Mandatory)][string]$PackagePath, [switch]$AllowDirty)
    $root = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
    $manifestPath = Join-Path $root 'release-manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'A verified production manifest is required before packaging.' }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if (-not $manifest.PackageSmokePassed -or -not $manifest.DependencyPackagingComplete) { throw 'Complete production package checks before creating an installer.' }
    if ($manifest.SourceDirty -and -not $AllowDirty) { throw 'Dirty-source production candidates require explicit -AllowDirty for a test installer.' }
    $expected = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest.Files) {
        if (-not $expected.TryAdd($entry.Path, $entry)) { throw 'Duplicate production manifest path.' }
    }
    $actual = @(Get-PhotoArchiveArtifactInventory $root | Where-Object Path -NE 'release-manifest.json')
    if ($actual.Count -ne $expected.Count) { throw 'Production payload files differ from the verified inventory.' }
    foreach ($entry in $actual) {
        if (-not $expected.ContainsKey($entry.Path) -or $expected[$entry.Path].Bytes -ne $entry.Bytes -or $expected[$entry.Path].Sha256 -ne $entry.Sha256) {
            throw ('Production payload changed after verification: ' + $entry.Path)
        }
    }
    $manifest
}

function Resolve-PhotoArchiveArtifactDirectory {
    param([Parameter(Mandatory)][string]$RepositoryPath, [Parameter(Mandatory)][string]$OutputDirectory)
    $repository = [IO.Path]::GetFullPath($RepositoryPath)
    $allowed = [IO.Path]::GetFullPath((Join-Path $repository 'artifacts/releases'))
    $full = [IO.Path]::GetFullPath($OutputDirectory, $repository)
    if (-not $full.StartsWith($allowed + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Release output must be a new directory beneath artifacts/releases/.'
    }
    if (Test-Path -LiteralPath $full) { throw 'Release output already exists; choose a new directory.' }
    $ancestor = Split-Path -Parent $full
    while ($ancestor.Length -ge $repository.Length) {
        if (Test-Path -LiteralPath $ancestor) {
            if ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Release output must not traverse symlinks or junctions.'
            }
        }
        if ($ancestor -eq $repository) { break }
        $ancestor = Split-Path -Parent $ancestor
    }
    $full
}

function Get-PhotoArchiveArtifactInventory {
    param([Parameter(Mandatory)][string]$PackagePath)
    $root = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
    $entries = Get-ChildItem -LiteralPath $root -Recurse -Force
    if (@($entries | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count -ne 0) {
        throw 'Release files must not contain symlinks or junctions.'
    }
    foreach ($file in @($entries | Where-Object { -not $_.PSIsContainer } | Sort-Object FullName)) {
        $relative = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
        if ($file.Extension -in @('.pdb','.cs','.csproj','.rs') -or $file.Name -like '*.Tests.*' -or $file.Name -like 'testhost*') {
            throw "Development/test artifact in production output: $relative"
        }
        if ($file.Extension -in @('.db','.sqlite','.sqlite3') -or $file.Name -in @('settings.json','settings.json.bak') -or
            $file.Name -match '(?:-wal|-shm|-journal|\.upgrade\.lock)$' -or $relative -match '^(?:DatabaseBackups|MetadataBackups|Deleted|Manifests|Logs)/') {
            throw "User data must not be included in the production payload: $relative"
        }
        [pscustomobject]@{Path=$relative; Bytes=$file.Length; Sha256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
    }
}

Export-ModuleMember -Function Get-PhotoArchiveReleaseSettings,Resolve-PhotoArchiveArtifactDirectory,Get-PhotoArchiveArtifactInventory,Test-PhotoArchiveProductionPayload
