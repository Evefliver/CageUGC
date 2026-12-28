# Build the pinned, separate MPL-2.0 command-line and desktop programs.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination, [string]$WorkRoot='')
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$revision='72d704c673d28f2f451893669b90ff1637915185'
$url='https://github.com/BillGoldenWater/mw_splat'
if(!$WorkRoot){$WorkRoot=Join-Path $repo 'artifacts\splat-build'}
$WorkRoot=[IO.Path]::GetFullPath($WorkRoot)
$dest=[IO.Path]::GetFullPath($Destination)
if(Test-Path -LiteralPath $dest){throw 'Choose a new, empty component destination.'}
New-Item -ItemType Directory -Path $WorkRoot -Force | Out-Null
$source=if($env:CAGE_SPLAT_SOURCE){(Resolve-Path -LiteralPath $env:CAGE_SPLAT_SOURCE).Path}else{Join-Path $WorkRoot "source-$revision"}
if(!(Test-Path -LiteralPath $source)){
    git init --quiet $source
    if($LASTEXITCODE){throw 'git init failed'}
    git -C $source fetch --quiet --depth=1 "$url.git" $revision
    if($LASTEXITCODE){throw 'mw_splat download failed'}
    git -C $source checkout --quiet --detach $revision
    if($LASTEXITCODE){throw 'mw_splat checkout failed'}
}
if((git -C $source rev-parse HEAD) -ne $revision -or
   (git -C $source rev-parse HEAD:Cargo.lock) -ne '5b5fbdca47c2a4f8665ba1501f77f67ffe5057b5'){
    throw 'Unexpected mw_splat revision or dependency lock'
}
$status=git -C $source status --porcelain --untracked-files=normal
if($LASTEXITCODE -or $status){throw 'Use an unmodified upstream checkout for the fitter.'}

$priorTarget=$env:CARGO_TARGET_DIR
$priorFlags=$env:CARGO_ENCODED_RUSTFLAGS
$priorStrip=$env:CARGO_PROFILE_RELEASE_STRIP
Push-Location -LiteralPath $source
try {
    $env:CARGO_TARGET_DIR=Join-Path $WorkRoot 'target'
    $env:CARGO_PROFILE_RELEASE_STRIP='symbols'
    $env:CARGO_ENCODED_RUSTFLAGS=@("--remap-path-prefix=$source=mw_splat","--remap-path-prefix=$env:CARGO_TARGET_DIR=build","--remap-path-prefix=$env:USERPROFILE=home") -join [char]31
    cargo build --locked --release --bin learn --bin mw_splat
    if($LASTEXITCODE){throw 'mw_splat build failed'}
    $metadata=cargo metadata --locked --offline --format-version 1 --filter-platform x86_64-pc-windows-msvc
    if($LASTEXITCODE){throw 'Cannot read dependency licenses'}
    $packages=($metadata|ConvertFrom-Json).packages
    New-Item -ItemType Directory -Path $dest | Out-Null
    $hashes=[ordered]@{}
    foreach($file in @('learn.exe','mw_splat.exe')){
        $exe=Join-Path $env:CARGO_TARGET_DIR "release\$file"
        Copy-Item -LiteralPath $exe -Destination $dest
        $hashes[$file]=(Get-FileHash -LiteralPath $exe).Hash
    }
    git archive --format=zip --prefix=mw_splat/ -o (Join-Path $dest 'source.zip') $revision
    if($LASTEXITCODE){throw 'Cannot package the upstream source'}
    Copy-Item -LiteralPath (Join-Path $source 'LICENSES\MPL-2.0.txt') -Destination $dest
    $licenses=Join-Path $WorkRoot ('licenses-'+[guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $licenses | Out-Null
    $list=foreach($item in $packages) {
        if($item.name -eq 'mw_splat'){continue}
        $crate=$item.name+'-'+$item.version
        $base=Split-Path -Parent $item.manifest_path
        $folder=Join-Path $licenses $crate
        $count=0
        foreach($file in (Get-ChildItem -LiteralPath $base -Recurse -File)){
            $rel=$file.FullName.Substring($base.Length+1)
            if($file.Name -match '(?i)licen[sc]e|copyright|^copying|^ofl|^notice|^authors|^ufl' -or $item.license -match 'MPL-2\.0'){
                $out=Join-Path $folder $rel
                New-Item -ItemType Directory -Path (Split-Path -Parent $out) -Force | Out-Null
                Copy-Item -LiteralPath $file.FullName -Destination $out
                $count++
            }
        }
        [ordered]@{crate=$crate;license=$item.license;authors=$item.authors;source=('https://crates.io/crates/'+$item.name+'/'+$item.version);files=$count}
    }
    $utf=[Text.UTF8Encoding]::new($false)
    [IO.File]::WriteAllText((Join-Path $licenses 'dependencies.json'),($list|ConvertTo-Json -Depth 6),$utf)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($licenses,(Join-Path $dest 'third-party.zip'))
    $meta=[ordered]@{source="$url/tree/$revision";commit=$revision;license='MPL-2.0';sha256=$hashes}
    [IO.File]::WriteAllText((Join-Path $dest 'component.json'),($meta|ConvertTo-Json -Depth 6),$utf)
    Write-Host "Packaged mw_splat $revision"
} finally {
    Pop-Location
    $env:CARGO_TARGET_DIR=$priorTarget
    $env:CARGO_ENCODED_RUSTFLAGS=$priorFlags
    $env:CARGO_PROFILE_RELEASE_STRIP=$priorStrip
}
