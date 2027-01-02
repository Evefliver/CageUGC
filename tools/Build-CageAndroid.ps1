[CmdletBinding()]
param([Parameter(Mandatory)][string]$Jdk,[Parameter(Mandatory)][string]$BuildTools,
      [Parameter(Mandatory)][string]$AndroidJar,[Parameter(Mandatory)][string]$WebRtcAar,
      [Parameter(Mandatory)][string]$Destination,[Parameter(Mandatory)][string]$SigningStore,
      [string]$Alias='preview')
$ErrorActionPreference='Stop'
function Assert-CageAndroidStep {if($LASTEXITCODE -ne 0){throw "Android tool exited with $LASTEXITCODE"}}
$src=Join-Path $PSScriptRoot '..\src\CageAndroid'
if(Test-Path -LiteralPath $Destination){throw 'Choose a new APK path.'}
if((Get-FileHash -LiteralPath $WebRtcAar).Hash -ne 'FC7C8D027EB33860CCBB7847988F7F942D44A92D1F575348BBA6C0250CDE4071'){throw 'Expected io.github.webrtc-sdk:android:144.7559.15'}
if(!$env:CAGE_APK_PASS){throw 'Provide CAGE_APK_PASS in the signing environment.'}
$work=Join-Path $PSScriptRoot ('..\.tmp\android-'+[guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work,"$work\dex","$work\classes"|Out-Null
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $WebRtcAar).Path,"$work\rtc")
$rtc="$work\rtc\classes.jar"
& "$Jdk\bin\javac.exe" -encoding UTF-8 -source 8 -target 8 -bootclasspath "$AndroidJar;$BuildTools\core-lambda-stubs.jar" -classpath $rtc -d "$work\classes" "$src\Viewer.java"
Assert-CageAndroidStep
& "$Jdk\bin\jar.exe" cf "$work\viewer.jar" -C "$work\classes" .
Assert-CageAndroidStep
& "$Jdk\bin\java.exe" -cp "$BuildTools\lib\d8.jar" com.android.tools.r8.D8 --min-api 26 --lib $AndroidJar --output "$work\dex" "$work\viewer.jar" $rtc
Assert-CageAndroidStep
& "$BuildTools\aapt2.exe" link -I $AndroidJar --manifest "$src\AndroidManifest.xml" -o "$work\base.apk"
Assert-CageAndroidStep
$zip=[IO.Compression.ZipFile]::Open("$work\base.apk",'Update')
try{
 foreach($f in Get-ChildItem "$work\rtc\jni\*\*.so"){
   [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$f.FullName,("lib/"+$f.Directory.Name+"/"+$f.Name))
 }
 [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$work\dex\classes.dex","classes.dex")
}finally{$zip.Dispose()}
& "$BuildTools\zipalign.exe" -p 4 "$work\base.apk" "$work\aligned.apk"
Assert-CageAndroidStep
& "$Jdk\bin\java.exe" -jar "$BuildTools\lib\apksigner.jar" sign --ks $SigningStore --ks-key-alias $Alias --ks-pass env:CAGE_APK_PASS --out $Destination "$work\aligned.apk"
Assert-CageAndroidStep
& "$Jdk\bin\java.exe" -jar "$BuildTools\lib\apksigner.jar" verify --verbose $Destination
Assert-CageAndroidStep
Get-FileHash $Destination
