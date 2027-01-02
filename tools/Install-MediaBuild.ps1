[CmdletBinding()]
param([string]$Archive='')
$ErrorActionPreference='Stop'
$build='ffmpeg-N-131247-g98908e3a4e-win64-lgpl'
$temp=Join-Path ([IO.Path]::GetTempPath()) ('cage-media-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp|Out-Null
if(!$Archive){
    $Archive=Join-Path $temp 'ffmpeg.zip'
    & curl.exe --fail --location --silent --show-error --retry 4 -o $Archive "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2027-01-01-12-40/$build.zip"
    if($LASTEXITCODE){throw 'Cannot download the pinned LGPL build.'}
}
if((Get-FileHash -LiteralPath $Archive).Hash -ne 'BA8BC82E0713A78D4998D5F712AFB482E8A6D1C993E56CA11AA5615637DDA55D'){throw 'Unexpected FFmpeg archive.'}
$zip=[IO.Compression.ZipFile]::OpenRead($Archive)
try{
    New-Item -ItemType Directory -Path "$temp\bin"|Out-Null
    foreach($file in @('bin/ffmpeg.exe','LICENSE.txt')){
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("$build/$file"),(Join-Path $temp $file))
    }
}finally{$zip.Dispose()}
$env:CageMediaDir="$temp\bin"
if($env:GITHUB_ENV){"CageMediaDir=$env:CageMediaDir"|Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8}
