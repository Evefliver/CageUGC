[CmdletBinding()]
param([Parameter(Mandatory)][string]$Tag,[Parameter(Mandatory)][string[]]$Assets,
      [Parameter(Mandatory)][string]$Notes,[Parameter(Mandatory)][string]$Repository)
$ErrorActionPreference='Stop'
if($Tag -cnotmatch '^v\d+\.\d+\.\d+(-beta\.[1-9]\d*)?$'){throw 'Invalid release tag.'}
$preview=$Tag.Contains('-beta.')
$api="https://api.github.com/repos/$Repository/releases"
$headers=@{Authorization="Bearer $env:GH_TOKEN";Accept='application/vnd.github+json';'User-Agent'='CageUGC-Publisher'}
function Read-Releases([string]$suffix){Invoke-RestMethod -Uri "$api$suffix" -Headers $headers -MaximumRetryCount 3 -RetryIntervalSec 4}
function Set-Release([string]$method,[string]$suffix,[hashtable]$fields){
    $body=[Text.Encoding]::UTF8.GetBytes(($fields|ConvertTo-Json -Compress))
    Invoke-RestMethod -Uri "$api$suffix" -Method $method -Headers $headers -ContentType 'application/json; charset=utf-8' -Body $body
}
$commit=(& git rev-parse HEAD).Trim()
if((& git rev-parse "$Tag^{commit}").Trim() -ne $commit){throw 'Checkout does not match tag.'}
$release=(Read-Releases '?per_page=100')|Where-Object tag_name -CEQ $Tag
if($release -and !$release.draft){throw 'Refusing to overwrite a published release.'}
$plan=@{}
foreach($file in $Assets){
    $item=Get-Item -LiteralPath $file
    $plan[$item.Name]=@{path=$item.FullName;bytes=$item.Length;digest="sha256:$((Get-FileHash -LiteralPath $file).Hash)"}
}
$preload=Join-Path $PSScriptRoot '..\src\CageUGC\Assets\EditorPreload.json'
if(Test-Path $preload){
    if(!$preview){throw 'Stable packages cannot include a preloaded editor.'}
    $meta=Get-Content $preload -Raw|ConvertFrom-Json
    if(!$release -or !$meta.parts.Count -or ($meta.parts|Measure-Object bytes -Sum).Sum -ne $meta.bytes){throw 'Missing editor draft or invalid preload index.'}
    foreach($part in $meta.parts){
        if($part.name -notmatch '^BetterUGC-\d+\.age\.\d{3}$' -or $plan.ContainsKey($part.name)){throw 'Bad editor asset name.'}
        $plan[$part.name]=@{bytes=$part.bytes;digest="sha256:$($part.sha256)"}
    }
}
if(!$release){$release=Set-Release POST '' @{tag_name=$Tag;name="CageUGC $Tag";target_commitish=$commit;draft=$true;prerelease=$preview;make_latest='false'}}
$id=$release.id
foreach($a in $release.assets){
    if(!$plan.ContainsKey($a.name)){throw "Unexpected draft asset $($a.name)"}
}
foreach($name in $plan.Keys){
    $part=$plan[$name]
    $existing=$release.assets|Where-Object name -CEQ $name
    if($existing.digest -eq $part.digest -and $existing.size -eq $part.bytes){continue}
    if(!$part.path){throw "Editor part missing or corrupt: $name"}
    if($existing){
        # These are generated assets of this unpublished draft only. Never touch optional data.
        Invoke-RestMethod -Method Delete -Uri "$api/assets/$($existing.id)" -Headers $headers |Out-Null
    }
    Write-Host "Uploading $name"
    $url="https://uploads.github.com/repos/$Repository/releases/$id/assets?name="+[Uri]::EscapeDataString($name)
    $result=Invoke-RestMethod -Uri $url -Method Post -InFile $part.path -Headers $headers -ContentType 'application/octet-stream' -TimeoutSec 600
    if($result.digest -ne $part.digest){throw "Integrity check failed: $name"}
}
$draft=Read-Releases "/$id"
if(!$draft.draft -or $draft.assets.Count -ne $plan.Count){throw 'Draft changed during upload.'}
foreach($a in $draft.assets){
    if($a.state -ne 'uploaded' -or $a.digest -ne $plan[$a.name].digest -or $a.size -ne $plan[$a.name].bytes){throw "Bad asset: $($a.name)"}
}
$latest=if($preview){'false'}else{'true'}
$r=Set-Release PATCH "/$id" @{name="CageUGC $Tag";target_commitish=$commit;body=[IO.File]::ReadAllText($Notes);prerelease=$preview;make_latest=$latest;draft=$false}
if($r.draft -or $r.prerelease -ne $preview -or $r.tag_name -cne $Tag){throw 'Unexpected release state.'}
Write-Host "Published $($r.html_url) with $($r.assets.Count) verified files."
