param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+\.0$')][string]$Version
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$expected = @('MusicBar.exe', 'MusicBar-Dock.exe')
$files = @(Get-ChildItem -LiteralPath $Directory -Force)
if ($files.Count -ne $expected.Count) { throw 'Expected exactly two release files' }
foreach ($file in $files) {
    $name = $file.Name
    if ($file.PSIsContainer -or $name -cnotin $expected -or
        ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected release entry $name"
    }

    $info = $file.VersionInfo
    $assembly = [Reflection.AssemblyName]::GetAssemblyName($file.FullName)
    if ($assembly.Name -cne $file.BaseName -or $info.OriginalFilename -cne $name -or
        $info.ProductName -cne 'MusicBar' -or $info.CompanyName -cne 'NANDIorg') {
        throw "Unexpected identity in $name"
    }
    if ($info.ProductVersion -cne $Version -or $info.FileVersion -cne $Version -or
        $assembly.Version.ToString() -cne $Version) { throw "Expected version $Version in $name" }
    $data = [IO.File]::ReadAllBytes($file.FullName)
    $offset = [BitConverter]::ToInt32($data, 0x3c)
    if ([BitConverter]::ToUInt16($data, $offset + 4) -ne 0x8664) { throw "$name is not x64" }

    Write-Host "Checked $name ($Version, x64)"
}
