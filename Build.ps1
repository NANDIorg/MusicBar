param([string]$Destination = (Join-Path $PSScriptRoot 'MusicBar.exe'))
$ErrorActionPreference = 'Stop'
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$fw = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$md = Join-Path $env:SystemRoot 'System32\WinMetadata'
$refs = @(
  "/r:$fw\System.Runtime.dll", "/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
  "/r:$fw\System.Xaml.dll", "/r:$fw\System.Drawing.dll", "/r:$fw\Accessibility.dll",
  "/r:$fw\WPF\PresentationFramework.dll", "/r:$fw\WPF\PresentationCore.dll",
  "/r:$fw\WPF\WindowsBase.dll", "/r:$fw\WPF\UIAutomationClient.dll", "/r:$fw\WPF\UIAutomationTypes.dll",
  "/r:$md\Windows.Foundation.winmd", "/r:$md\Windows.Media.winmd", "/r:$md\Windows.Storage.winmd"
)
Push-Location -LiteralPath (Join-Path $PSScriptRoot 'src')
try {
    & "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /win32manifest:app.manifest /win32icon:MusicBar.ico /resource:Bar.xaml,Bar.xaml /resource:..\LICENSE,MusicBar.LICENSE.txt "/out:$Destination" @refs ProductInfo.cs MusicBar.cs MediaBridge.cs AudioMixer.cs Placement.cs LikeBridge.cs
    if ($LASTEXITCODE -ne 0) { throw 'MusicBar build failed.' }
    Get-Item -LiteralPath $Destination | Select-Object Name,Length
} finally {
    Pop-Location
}
