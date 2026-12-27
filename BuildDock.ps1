param([string]$Destination = (Join-Path $PSScriptRoot 'MusicBar-Dock.exe'), [switch]$Test)
$ErrorActionPreference = 'Stop'
if ($Test -and !$PSBoundParameters.ContainsKey('Destination')) {
    $Destination = Join-Path $PSScriptRoot 'DockCheck.exe'
}
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$fw = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$md = Join-Path $env:SystemRoot 'System32\WinMetadata'
$refs = @(
  "/r:$fw\System.Runtime.dll", "/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
  "/r:$fw\System.Xaml.dll", "/r:$fw\Accessibility.dll", "/r:$fw\System.Web.Extensions.dll",
  "/r:$fw\System.Windows.Forms.dll", "/r:$fw\System.Drawing.dll",
  "/r:$fw\WPF\PresentationFramework.dll", "/r:$fw\WPF\PresentationCore.dll", "/r:$fw\WPF\WindowsBase.dll",
  "/r:$md\Windows.Foundation.winmd", "/r:$md\Windows.Media.winmd", "/r:$md\Windows.Storage.winmd"
)
$options = @('/target:winexe')
$extra = @()
if ($Test) { $options = @('/target:exe','/main:MusicBar.DockCheck'); $extra=@('DockCheck.cs') }
Push-Location -LiteralPath (Join-Path $PSScriptRoot 'src')
try {
    & "$fw\csc.exe" /nologo @options /platform:x64 /optimize+ /codepage:65001 /win32manifest:app.manifest /win32icon:MusicBar.ico /resource:Dock.html,Dock.html /resource:Dock.xaml,Dock.xaml /resource:..\LICENSE,MusicBar.LICENSE.txt "/out:$Destination" @refs ProductInfo.cs DockApp.cs DockTray.cs DockServer.cs DockStats.cs DockUsb.cs DockWindowsPhones.cs MediaBridge.cs AudioMixer.cs DockLike.cs @extra
    if ($LASTEXITCODE -ne 0) { throw 'MusicBar Dock build failed.' }
    Get-Item -LiteralPath $Destination | Select-Object Name,Length
} finally {
    Pop-Location
}
