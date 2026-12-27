param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+\.0$')][string]$Version,
    [switch]$RequireSignature
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$expected = @('MusicBar.exe', 'MusicBar-Dock.exe')
$files = @(Get-ChildItem -LiteralPath $Directory -Force)
if ($files.Count -ne $expected.Count) { throw 'Expected exactly two release files' }
$signer = $null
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

    if ($RequireSignature) {
        $sig = Get-AuthenticodeSignature -LiteralPath $file.FullName
        if ($sig.Status -ne 'Valid' -or $sig.SignatureType -ne 'Authenticode' -or
            !$sig.SignerCertificate -or !$sig.TimeStamperCertificate) {
            throw "Expected a valid timestamped Authenticode signature on $name ($($sig.Status))"
        }
        $publisher = $sig.SignerCertificate.GetNameInfo(
            [Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
        if ($publisher -cne 'SignPath Foundation') { throw "Unexpected publisher on $name" }
        if ($signer -and $signer -ne $sig.SignerCertificate.Thumbprint) {
            throw 'The two signatures use different certificates'
        }
        $signer = $sig.SignerCertificate.Thumbprint
    }
    Write-Host "Checked $name ($Version, x64, signature required: $RequireSignature)"
}
