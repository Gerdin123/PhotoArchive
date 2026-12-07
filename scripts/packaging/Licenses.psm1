Set-StrictMode -Version Latest

function Copy-PhotoArchiveLegalFiles {
    param([string]$Source,[string]$Destination,[string[]]$Additional=@())
    $root=(Resolve-Path -LiteralPath $Source).ProviderPath
    $selected=@(Get-ChildItem -LiteralPath $root -File | Where-Object Name -Match '^(?:LICENSE|LICENCE|COPYING|COPYRIGHT|NOTICE|THIRD.PARTY.NOTICES)(?:[._-]|$)')
    foreach ($relative in $Additional) {
        $full=[IO.Path]::GetFullPath($relative,$root)
        if (-not $full.StartsWith($root+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'License path escapes its package.' }
        $selected+=Get-Item -LiteralPath $full
    }
    $selected=@($selected | Sort-Object FullName -Unique)
    if ($selected.Count -eq 0) { return @() }
    $null=New-Item -ItemType Directory -Path $Destination -Force
    foreach ($file in $selected) {
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'License inputs must not be links.' }
        $target=Join-Path $Destination $file.Name
        if (Test-Path -LiteralPath $target) { throw 'Duplicate license output filename.' }
        Copy-Item -LiteralPath $file.FullName -Destination $target
        [pscustomobject]@{File=$file.Name;Sha256=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()}
    }
}

function Copy-PhotoArchiveLicenseBundle {
    param([Parameter(Mandatory)][string]$RepositoryPath,[Parameter(Mandatory)][string]$PackagePath)
    $destination=Join-Path $PackagePath 'licenses'
    if (Test-Path -LiteralPath $destination) { throw 'License output exists; use a new production folder.' }
    $null=New-Item -ItemType Directory -Path $destination
    $catalogRoot=Join-Path $RepositoryPath 'eng/licenses'
    $catalog=Get-Content -LiteralPath (Join-Path $catalogRoot 'upstream.json') -Raw | ConvertFrom-Json
    foreach ($entry in $catalog.Files) {
        $path=[IO.Path]::GetFullPath($entry.File,$catalogRoot)
        if (-not $path.StartsWith([IO.Path]::GetFullPath($catalogRoot)+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or
            (Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.Sha256) { throw 'Upstream license provenance/hash differs.' }
    }
    $assets=Get-Content -LiteralPath (Join-Path $RepositoryPath 'src/PhotoArchive.App/obj/project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
    $cache=@($assets.packageFolders.Keys)[0]
    $dependencies=Get-Content -LiteralPath (Join-Path $PackagePath 'PhotoArchive.App.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    $keys=@($dependencies.libraries.Keys | Where-Object { $dependencies.libraries[$_].type -eq 'package' })
    $keys+=@($assets.libraries.Keys | Where-Object { $_ -like 'VideoLAN.LibVLC.Windows/*' })
    $runtime=Get-Content -LiteralPath (Join-Path $PackagePath 'PhotoArchive.App.runtimeconfig.json') -Raw | ConvertFrom-Json
    $framework=@($runtime.runtimeOptions.includedFrameworks | Where-Object name -EQ 'Microsoft.NETCore.App')
    if ($framework.Count -ne 1) { throw 'Cannot identify the bundled .NET runtime license version.' }
    $keys+='Microsoft.NETCore.App.Runtime.win-x64/'+$framework[0].version
    $inventory=@()
    foreach ($key in @($keys | Sort-Object -Unique)) {
        $id,$version=$key.Split('/')
        $folder=Join-Path $cache $key.ToLowerInvariant()
        $spec=@(Get-ChildItem -LiteralPath $folder -Filter '*.nuspec' -File)
        if ($spec.Count -ne 1) { throw ('Missing package metadata: '+$key) }
        [xml]$xml=Get-Content -LiteralPath $spec[0].FullName -Raw
        $metadata=$xml.SelectSingleNode('/*[local-name()="package"]/*[local-name()="metadata"]')
        $license=$metadata.SelectSingleNode('*[local-name()="license"]')
        $repo=$metadata.SelectSingleNode('*[local-name()="repository"]')
        $subdirectory='nuget/'+$id+'/'+$version
        $target=Join-Path $destination $subdirectory
        $legal=@(Copy-PhotoArchiveLegalFiles $folder $target)
        $fallback=@($catalog.Files | Where-Object {
            $_.Version -eq $version -and ($_.Package -eq $id -or
                ($_.Package -eq 'Avalonia' -and $id -like 'Avalonia.*') -or
                ($_.Package -eq 'Microsoft.EntityFrameworkCore' -and $id -like 'Microsoft.*') -or
                ($_.Package -eq 'SQLitePCLRaw' -and $id -like 'SQLitePCLRaw.*'))
        })
        foreach ($entry in $fallback) {
            $null=New-Item -ItemType Directory -Path $target -Force
            $name='upstream-'+[IO.Path]::GetFileName($entry.File)
            Copy-Item -LiteralPath (Join-Path $catalogRoot $entry.File) -Destination (Join-Path $target $name)
            $legal += [pscustomobject]@{File=$name;Sha256=$entry.Sha256}
        }
        if ($legal.Count -eq 0 -or $null -eq $license) { throw ('Missing license material: '+$key) }
        Copy-Item -LiteralPath $spec[0].FullName -Destination (Join-Path $target 'package.nuspec')
        $inventory += [ordered]@{Ecosystem='NuGet';Name=$id;Version=$version;License=$license.InnerText;Repository=if($repo){$repo.GetAttribute('url')}else{$null};Revision=if($repo){$repo.GetAttribute('commit')}else{$null};Directory=$subdirectory;Files=$legal}
    }
    $json=& cargo metadata --locked --format-version 1 --filter-platform x86_64-pc-windows-msvc --manifest-path (Join-Path $RepositoryPath 'src/PhotoArchive.Preprocessor/Cargo.toml')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect locked Rust licenses.' }
    $cargo=($json -join "`n") | ConvertFrom-Json
    $resolved=@($cargo.resolve.nodes | ForEach-Object id)
    foreach ($package in @($cargo.packages | Where-Object { $_.source -and $_.id -in $resolved } | Sort-Object name,version)) {
        $source=Split-Path -Parent $package.manifest_path
        $relative='cargo/'+$package.name+'/'+$package.version
        $extra=if($package.license_file){@($package.license_file)}else{@()}
        $legal=@(Copy-PhotoArchiveLegalFiles $source (Join-Path $destination $relative) $extra)
        if ($legal.Count -eq 0 -or -not $package.license) { throw ('Missing Rust license material: '+$package.name) }
        $inventory += [ordered]@{Ecosystem='Cargo';Name=$package.name;Version=$package.version;License=$package.license;Repository=$package.repository;Directory=$relative;Files=$legal}
    }
    $sysroot=(& rustc --print sysroot).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Cannot identify Rust standard library notices.' }
    $rustNotices=Join-Path $sysroot 'share/doc/rust/COPYRIGHT-library.html'
    if (-not (Test-Path -LiteralPath $rustNotices)) { throw 'Rust standard library copyright material is missing.' }
    $null=New-Item -ItemType Directory -Path (Join-Path $destination 'rust-standard-library')
    Copy-Item -LiteralPath $rustNotices -Destination (Join-Path $destination 'rust-standard-library/COPYRIGHT-library.html')
    Copy-Item -LiteralPath (Join-Path $catalogRoot 'upstream.json') -Destination (Join-Path $destination 'upstream-provenance.json')
    Copy-Item -LiteralPath (Join-Path $catalogRoot 'README.txt') -Destination (Join-Path $destination 'README.txt')
    [ordered]@{SchemaVersion=1;CollectionComplete=$true;RedistributionReviewComplete=$false;Packages=$inventory;
        RustToolchain=(& rustc --version);ExternalTools='ExifTool/Perl licenses remain beside tools/exiftool; see its provenance.json';
        PendingReview=@('Exact LibVLC native build/contribution source and module license mapping','Velopack native installer/updater transitive notices and source mapping','Native codec source/replacement and static MSVC runtime redistribution review')} |
        ConvertTo-Json -Depth 9 | Set-Content -LiteralPath (Join-Path $destination 'inventory.json') -Encoding utf8
}

Export-ModuleMember -Function Copy-PhotoArchiveLicenseBundle,Copy-PhotoArchiveLegalFiles
