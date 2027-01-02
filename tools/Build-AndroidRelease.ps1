[CmdletBinding()]
param([Parameter(Mandatory)][string]$Tag,[string]$Sdk=$env:ANDROID_HOME,[string]$Jdk=$env:JAVA_HOME_17_X64,
      [string]$Destination='', [string]$BuildTools='', [string]$PlatformJar='', [string]$LocalAar='')
$ErrorActionPreference='Stop'
if(!$env:CAGE_ANDROID_KEYSTORE -or !$env:CAGE_APK_PASS){throw 'Missing Android signing credentials.'}
$repo=Split-Path $PSScriptRoot -Parent
$version=$Tag.Substring(1)
[xml]$app=Get-Content "$repo\src\CageAndroid\AndroidManifest.xml" -Raw
if($app.manifest.versionName.Split('+')[0] -cne $version){throw 'Android tag mismatch.'}
$tools=if($BuildTools){$BuildTools}else{"$Sdk\build-tools\35.0.0"}
$jar=if($PlatformJar){$PlatformJar}else{"$Sdk\platforms\android-35\android.jar"}
if(!(Test-Path $jar) -or !(Test-Path "$tools\aapt2.exe")){
    $sdkmanager=Get-ChildItem "$Sdk\cmdline-tools\*\bin\sdkmanager.bat" |Select-Object -Last 1
    if(!$sdkmanager){throw 'Missing Android SDK.'}
    & $sdkmanager.FullName 'platforms;android-35' 'build-tools;35.0.0'
    if($LASTEXITCODE){throw 'SDK install failed.'}
}
$dest=if($Destination){$Destination}else{"$repo\artifacts\release\CageUGC-$version-android.apk"}
$tmp=Join-Path $env:RUNNER_TEMP ('mobile-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp|Out-Null
$aar=$LocalAar
if(!$aar){
$aar="$tmp\webrtc.aar"
& curl.exe --fail --location --silent --show-error --retry 4 -o $aar 'https://repo.maven.apache.org/maven2/io/github/webrtc-sdk/android/144.7559.15/android-144.7559.15.aar'
if($LASTEXITCODE){throw 'WebRTC download failed.'}
}
$store="$tmp\release.p12"
try{
    [IO.File]::WriteAllBytes($store,[Convert]::FromBase64String($env:CAGE_ANDROID_KEYSTORE))
    & "$PSScriptRoot\Build-CageAndroid.ps1" -Jdk $Jdk -BuildTools $tools -AndroidJar $jar -WebRtcAar $aar -Destination $dest -SigningStore $store -Alias cageugc
    $cert=& "$Jdk\bin\java.exe" -jar "$tools\lib\apksigner.jar" verify --print-certs $dest
    if($LASTEXITCODE -or !($cert -match 'SHA-256 digest: 86fa359dfd6c6610f33d0846a0405f9e2df1a90ff2bdab12647a79550e8bfda5$')){throw 'Unexpected Android signer.'}
    ((Get-FileHash $dest).Hash+'  '+(Split-Path $dest -Leaf))|Set-Content "$dest.sha256" -Encoding ascii
}finally{if(Test-Path -LiteralPath $store){Remove-Item -LiteralPath $store -Force}}
