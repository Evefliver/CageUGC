# Build the pinned, separate MPL-2.0 command-line and desktop programs.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination, [string]$WorkRoot='',
      [Parameter(Mandatory)][string]$OutputRoot,[Parameter(Mandatory)][string]$Package)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$revision='72d704c673d28f2f451893669b90ff1637915185'
$url='https://github.com/BillGoldenWater/mw_splat'
if(!$WorkRoot){$WorkRoot=Join-Path $repo 'artifacts\splat-build'}
$WorkRoot=[IO.Path]::GetFullPath($WorkRoot)
$catalog=[IO.Path]::GetFullPath($Destination)
$dest=$catalog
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
# Apply the two incremental patches only to a fresh throwaway tree.
$tree=Join-Path $WorkRoot ('splat-'+[guid]::NewGuid().ToString('N'))
$raw="$tree.zip"
git -C $source -c core.autocrlf=false archive --format=zip -o $raw $revision
if($LASTEXITCODE){throw 'Cannot export mw_splat'}
[IO.Compression.ZipFile]::ExtractToDirectory($raw,$tree)
git -C $tree init --quiet
if($LASTEXITCODE){throw 'Cannot initialize build tree'}
New-Item -ItemType Directory $catalog -Force|Out-Null
$entries=@()
Push-Location -LiteralPath $tree
try {
    $env:CARGO_TARGET_DIR=Join-Path $WorkRoot 'target'
    $env:CARGO_PROFILE_RELEASE_STRIP='symbols'
    $env:CARGO_ENCODED_RUSTFLAGS=@("--remap-path-prefix=$tree=mw_splat","--remap-path-prefix=$env:CARGO_TARGET_DIR=build","--remap-path-prefix=$env:USERPROFILE=home") -join [char]31
    # The baseline keeps the upstream algorithm. Label only the window and CLI.
    $app=Join-Path $tree 'src/app.rs'
    $cli=Join-Path $tree 'src/bin/learn.rs'
    $upApp=[IO.File]::ReadAllText($app)
    $upCli=[IO.File]::ReadAllText($cli)
    $utf=[Text.UTF8Encoding]::new($false)
    function Set-FitterVersion([string]$id) {
        $text=[IO.File]::ReadAllText($cli)
        if(!$text.Contains('#[derive(Parser)]')){throw 'Missing CLI declaration'}
        [IO.File]::WriteAllText($cli,$text.Replace('#[derive(Parser)]',('#[derive(Parser)]' + [char]10 + '#[command(version = "0.1.0+20261230.' + $id + '")]')),$utf)
    }
    function Export-FitterSource([string]$output) {
        git -c core.autocrlf=false add --force -- .
        if($LASTEXITCODE){throw 'Cannot stage patched source'}
        $treeId=git write-tree
        if($LASTEXITCODE){throw 'Cannot snapshot patched source'}
        git -c core.autocrlf=false archive --format=zip --prefix=mw_splat/ -o $output $treeId
        if($LASTEXITCODE){throw 'Cannot package source'}
    }
    [IO.File]::WriteAllText($app,$upApp.Replace('ViewportBuilder::default();','ViewportBuilder::default().with_title("mw_splat 0.1.0+20261230.opt1-plus");'),$utf)
    Set-FitterVersion 'opt1-plus'
    Export-FitterSource "$tree-plus.zip"
    cargo build --locked --release --bin learn --bin mw_splat
    if($LASTEXITCODE){throw 'Upstream build failed'}
    foreach($file in @('learn.exe','mw_splat.exe')){
        Copy-Item -LiteralPath (Join-Path $env:CARGO_TARGET_DIR "release\$file") -Destination "$tree-original-$file"
    }
    [IO.File]::WriteAllText($app,$upApp,$utf)
    [IO.File]::WriteAllText($cli,$upCli,$utf)
    foreach($id in @('opt1-flash','opt1-pro')){
    $patchName=if($id -eq 'opt1-flash'){'opt1.patch'}else{'opt2.patch'}
    $patch=Join-Path $PSScriptRoot "splat/$patchName"
    git -c core.autocrlf=false apply --whitespace=nowarn $patch
    if($LASTEXITCODE){throw "Cannot apply $id changes"}
    $dest="$tree-$id"
    if($id -eq 'opt1-flash'){
        $flashCli=[IO.File]::ReadAllText($cli)
        Set-FitterVersion $id
    }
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
    if($id -eq 'opt1-flash'){
        foreach($file in @('learn.exe','mw_splat.exe')){
            $original=Join-Path $dest "opt1-plus-$file"
            Copy-Item -LiteralPath "$tree-original-$file" -Destination $original
            $hashes["opt1-plus-$file"]=(Get-FileHash -LiteralPath $original).Hash
        }
        Copy-Item -LiteralPath "$tree-plus.zip" -Destination (Join-Path $dest 'opt1-plus-source.zip')
    }
    if($id -eq 'opt1-pro'){
        cargo test --locked --release --test focus --test editor
        if($LASTEXITCODE){throw 'OPT2 checks failed'}
    }
    Export-FitterSource (Join-Path $dest 'source.zip')
    if($id -eq 'opt1-flash'){[IO.File]::WriteAllText($cli,$flashCli,$utf)}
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
    $meta=[ordered]@{engine=$id;build="0.1.0+20261230.$id";source="$url/tree/$revision";commit=$revision;license='MPL-2.0';sha256=$hashes}
    [IO.File]::WriteAllText((Join-Path $dest 'component.json'),($meta|ConvertTo-Json -Depth 6),$utf)
    $bundle=if($id -eq 'opt1-flash'){'opt1-flash-opt1-plus'}else{$id}
    $name="$Package.$bundle.zip"
    $outPath=Join-Path $OutputRoot $name
    [IO.Compression.ZipFile]::CreateFromDirectory($dest,$outPath)
    $entries+=[ordered]@{engine=$id;build=$meta.build;archive=$name;bytes=(Get-Item $outPath).Length;digest=(Get-FileHash $outPath).Hash;executables=$hashes}
    Write-Host "Packaged mw_splat $revision $id"
    }
    [IO.File]::WriteAllText((Join-Path $catalog 'catalog.json'),(ConvertTo-Json -InputObject $entries -Depth 6),$utf)
} finally {
    Pop-Location
    $env:CARGO_TARGET_DIR=$priorTarget
    $env:CARGO_ENCODED_RUSTFLAGS=$priorFlags
    $env:CARGO_PROFILE_RELEASE_STRIP=$priorStrip
}
