param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+\.0$')][string]$Version,
    [switch]$WithAndroid
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$expected = @('MusicBar.exe')
if ($WithAndroid) { $expected += 'MusicBar.apk' }
$files = @(Get-ChildItem -LiteralPath $Directory -Force)
if ($files.Count -ne $expected.Count) { throw "Expected $expected in the release directory" }
foreach ($entry in $files) {
    if ($entry.PSIsContainer -or $entry.Name -cnotin $expected -or
        ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected release entry $($entry.Name)"
    }
}

$file = Get-Item -LiteralPath (Join-Path $Directory 'MusicBar.exe')
$info = $file.VersionInfo
$assembly = [Reflection.AssemblyName]::GetAssemblyName($file.FullName)
if ($assembly.Name -cne 'MusicBar' -or $info.OriginalFilename -cne $file.Name -or
    $info.ProductName -cne 'MusicBar' -or $info.CompanyName -cne 'NANDIorg') {
    throw 'Unexpected identity in MusicBar.exe'
}
if ($info.ProductVersion -cne $Version -or $info.FileVersion -cne $Version -or
    $assembly.Version.ToString() -cne $Version) { throw "Expected version $Version in MusicBar.exe" }

# Inspect the assembly without executing it. Both interfaces must ship together.
$stream = $file.OpenRead()
try {
    $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        if ($pe.PEHeaders.CoffHeader.Machine.ToString() -ne 'Amd64') { throw 'MusicBar.exe is not x64' }
        $metadata = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $resources = foreach ($handle in $metadata.ManifestResources) {
            $entry = $metadata.GetManifestResource($handle)
            if ($entry.Implementation.IsNil) { $metadata.GetString($entry.Name) }
        }
        foreach ($name in 'Bar.xaml', 'Dock.xaml', 'Dock.html', 'MusicBar.LICENSE.txt') {
            if ($name -cnotin $resources) { throw "Missing embedded resource $name" }
        }
    } finally { $pe.Dispose() }
} finally { $stream.Dispose() }
Write-Host "Checked MusicBar.exe ($Version, x64, widget and Dock)"

if ($WithAndroid) {
    # Use the APK signed and tested on the maintainer's PC. CI has no signing key.
    $android = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'release/android.json') | ConvertFrom-Json
    $apk = Join-Path $Directory 'MusicBar.apk'
    if ($android.version -cne ([version]$Version).ToString(3) -or
        $android.sha256 -cnotmatch '^[a-f0-9]{64}$' -or
        (Get-FileHash -LiteralPath $apk -Algorithm SHA256).Hash -ne $android.sha256) {
        throw 'Android release version or digest mismatch'
    }
    Write-Host "Checked signed MusicBar.apk against the recorded SHA-256 ($($android.version))"
}
