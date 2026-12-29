# Derive every module from the already verified portable tree.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$StageDir,[Parameter(Mandatory)][string]$OutputRoot)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package=Split-Path $StageDir -Leaf
$groups=[ordered]@{Core=@();Runtime=@();Resources=@();Graphics=@();Studio=@()}
foreach($file in Get-ChildItem -LiteralPath $StageDir -Recurse -File -Force|Sort-Object FullName) {
    $path=$file.FullName.Substring($StageDir.Length+1).Replace('\','/')
    $id=switch -Regex ($path) {
        '^Modules/Graphics/' {'Graphics';break}
        '^Modules/Studio/' {'Studio';break}
        '^Resources/' {'Resources';break}
        '^Runtime/(?!CageUGC\.)' {'Runtime';break}
        default {'Core'}
    }
    $groups[$id]+=[ordered]@{path=$path;bytes=$file.Length;hash=(Get-FileHash -LiteralPath $file.FullName).Hash}
}
$parts=foreach($id in $groups.Keys) {
    if(!$groups[$id].Count){throw "Empty module $id"}
    $output=Join-Path $OutputRoot "$package.$id.zip"
    $zip=[IO.Compression.ZipFile]::Open($output,[IO.Compression.ZipArchiveMode]::Create)
    try{
        foreach($item in $groups[$id]){
            $source=Join-Path $StageDir $item.path
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$source,"$package/$($item.path)",[IO.Compression.CompressionLevel]::Optimal)
        }
    } finally {$zip.Dispose()}
    [ordered]@{id=$id;hash=(Get-FileHash -LiteralPath $output).Hash;bytes=(Get-Item -LiteralPath $output).Length;files=$groups[$id]}
}
$fileName="$package.modules.json"
$index=Join-Path $OutputRoot $fileName
$utf8=[Text.UTF8Encoding]::new($false)
$json=[ordered]@{schema=1;package=$package;parts=$parts}|ConvertTo-Json -Depth 6 -Compress
[IO.File]::WriteAllText($index,$json,$utf8)
[IO.File]::WriteAllText("$index.sha256","$((Get-FileHash -LiteralPath $index).Hash)  $fileName"+[Environment]::NewLine,$utf8)
