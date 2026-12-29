param(
    [string]$SdkRoot = $(if ($env:ANDROID_HOME) { $env:ANDROID_HOME } elseif ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { Join-Path $env:USERPROFILE 'AppData\Local\Android\Sdk' }),
    [string]$TestRoot = (Join-Path $env:TEMP 'musicbar-pages-tests')
)
$ErrorActionPreference = 'Stop'
$sdkSources = Join-Path $SdkRoot 'sources\android-36'
if (!(Test-Path -LiteralPath $sdkSources)) { throw 'Install Sources for Android 36 to run the optional parser tests.' }
$classes = Join-Path $TestRoot ([Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $classes | Out-Null
$src = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\org\nandiorg\musicbar'
$files = @(
    "$sdkSources\android\ravenwood\annotation\RavenwoodKeepWholeClass.java",
    "$sdkSources\android\util\JsonReader.java", "$sdkSources\android\util\JsonScope.java",
    "$sdkSources\android\util\JsonToken.java", "$sdkSources\android\util\MalformedJsonException.java",
    "$sdkSources\com\android\internal\util\StringPool.java",
    "$src\Session.java", "$src\PageJson.java", "$src\PagePublisher.java",
    "$PSScriptRoot\SessionTest.java", "$PSScriptRoot\PageJsonTest.java"
)
& javac -encoding UTF-8 -d $classes @files
if ($LASTEXITCODE) { throw 'Page publication test compilation failed' }
& java -cp $classes org.nandiorg.musicbar.PageJsonTest
if ($LASTEXITCODE) { throw 'Page publication tests failed' }
