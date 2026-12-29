param(
    [string]$BuildRoot = (Join-Path $env:LOCALAPPDATA 'MusicBar\android-build'),
    [string]$SdkRoot = $(if ($env:ANDROID_HOME) { $env:ANDROID_HOME } elseif ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { Join-Path $env:USERPROFILE 'AppData\Local\Android\Sdk' }),
    [string]$BuildTools = '36.1.0',
    [string]$JavaHome = $env:JAVA_HOME,
    [string]$Assets = (Join-Path $PSScriptRoot 'assets')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Invoke-AndroidTool([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with code $LASTEXITCODE." }
}
function Get-JdkTool([string]$Name) {
    if ($JavaHome) { return Join-Path $JavaHome "bin\$Name.exe" }
    return (Get-Command "$Name.exe" -CommandType Application | Select-Object -First 1).Source
}

$BuildRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BuildRoot)
$repo = (Split-Path -Parent $PSScriptRoot).TrimEnd('\') + '\'
if (($BuildRoot.TrimEnd('\') + '\').StartsWith($repo, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The local signing key must stay outside the source tree. Choose another -BuildRoot.'
}
$android = Join-Path $SdkRoot 'platforms\android-36\android.jar'
$tools = Join-Path $SdkRoot "build-tools\$BuildTools"
$aapt = Join-Path $tools 'aapt2.exe'
$align = Join-Path $tools 'zipalign.exe'
$d8 = Join-Path $tools 'lib\d8.jar'
$sign = Join-Path $tools 'lib\apksigner.jar'
$java = Get-JdkTool java
$javac = Get-JdkTool javac
$keytool = Get-JdkTool keytool
$html = (Get-Item -LiteralPath (Join-Path $Assets 'index.html')).FullName
foreach ($file in $android,$aapt,$align,$d8,$sign,$java,$javac,$keytool) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required tool missing at $file" }
}
$source = [IO.File]::ReadAllText($html)
if (!$source.Contains('<head>') -or !$source.Contains('<script>')) {
    throw 'Expected a self-contained HTML dashboard with <head> and <script> tags.'
}
$run = Join-Path $BuildRoot ('build-' + [Guid]::NewGuid().ToString('N'))
$keys = Join-Path $BuildRoot 'keys'
$classes = Join-Path $run 'classes'
$dex = Join-Path $run 'dex'
$data = Join-Path $run 'assets'
$compiled = Join-Path $run 'res.zip'
$unsigned = Join-Path $run 'unsigned.apk'
$aligned = Join-Path $run 'aligned.apk'
$signed = Join-Path $run 'MusicBar.apk'
$apk = Join-Path $BuildRoot 'MusicBar.apk'
New-Item -ItemType Directory -Force -Path $keys,$classes,$dex,$data | Out-Null
Copy-Item -LiteralPath $html -Destination (Join-Path $data 'index.html')
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $data 'LICENSE.txt')
Invoke-AndroidTool $aapt @('compile','--dir',(Join-Path $PSScriptRoot 'res'),'-o',$compiled)
Invoke-AndroidTool $aapt @('link','-I',$android,'--manifest',(Join-Path $PSScriptRoot 'AndroidManifest.xml'),'-A',$data,'-o',$unsigned,$compiled)
$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.java' -File -Recurse | ForEach-Object { $_.FullName })
$options = @('-encoding','UTF-8','-source','8','-target','8','-Xlint:-options','-classpath',$android,'-d',$classes)
Invoke-AndroidTool $javac ($options + $sources)
$testClasses = Join-Path $run 'test-classes'
New-Item -ItemType Directory -Path $testClasses | Out-Null
Invoke-AndroidTool $javac @('-encoding','UTF-8','-classpath',$classes,'-d',$testClasses,(Join-Path $PSScriptRoot 'tests\SessionTest.java'))
Invoke-AndroidTool $java @('-classpath',"$testClasses;$classes",'org.nandiorg.musicbar.SessionTest',$html)
$objects = @(Get-ChildItem -LiteralPath $classes -Filter '*.class' -File -Recurse | ForEach-Object { $_.FullName })
Invoke-AndroidTool $java (@('-cp',$d8,'com.android.tools.r8.D8','--release','--min-api','28','--lib',$android,'--output',$dex) + $objects)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open($unsigned,[IO.Compression.ZipArchiveMode]::Update)
try {
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $dex 'classes.dex'),'classes.dex',[IO.Compression.CompressionLevel]::NoCompression) | Out-Null
} finally {
    $zip.Dispose()
}
Invoke-AndroidTool $align @('4',$unsigned,$aligned)

# Never put key material in the repository, APK, output log or command line.
$store = Join-Path $keys 'musicbar.p12'
$pass = Join-Path $keys 'password.txt'
$aliasName = 'musicbar-local'
if ((Test-Path -LiteralPath $store) -ne (Test-Path -LiteralPath $pass)) {
    throw 'Incomplete local key directory. Restore the original key and password files before updating.'
}
if (!(Test-Path -LiteralPath $store)) {
    $bytes = [byte[]]::new(32)
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    [IO.File]::WriteAllText($pass,[Convert]::ToBase64String($bytes),[Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $keys '.gitignore'),"*",[Text.Encoding]::ASCII)
    Invoke-AndroidTool $keytool @('-genkeypair','-keystore',$store,'-storetype','PKCS12','-alias',$aliasName,'-storepass:file',$pass,'-keypass:file',$pass,'-dname','CN=MusicBar Local Development','-keyalg','RSA','-keysize','3072','-validity','10000','-noprompt')
}
Invoke-AndroidTool $java @('-jar',$sign,'sign','--ks',$store,'--ks-type','PKCS12','--ks-key-alias',$aliasName,'--ks-pass',"file:$pass",'--v4-signing-enabled','false','--out',$signed,$aligned)
Invoke-AndroidTool $align @('-c','4',$signed)
Invoke-AndroidTool $java @('-jar',$sign,'verify','--verbose',$signed)
Copy-Item -LiteralPath $signed -Destination $apk -Force
Get-Item -LiteralPath $apk | Select-Object FullName,Length
