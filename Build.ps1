param([string]$Destination = (Join-Path $PSScriptRoot 'MusicBar.exe'), [switch]$Test)
$ErrorActionPreference = 'Stop'
if ($Test -and !$PSBoundParameters.ContainsKey('Destination')) {
    $Destination = Join-Path $PSScriptRoot 'DockCheck.exe'
}
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$fw = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$md = Join-Path $env:SystemRoot 'System32\WinMetadata'
$refs = @(
  "/r:$fw\System.Runtime.dll", "/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
  "/r:$fw\System.Xaml.dll", "/r:$fw\System.Drawing.dll", "/r:$fw\Accessibility.dll",
  "/r:$fw\System.Web.Extensions.dll", "/r:$fw\System.Windows.Forms.dll",
  "/r:$fw\WPF\PresentationFramework.dll", "/r:$fw\WPF\PresentationCore.dll",
  "/r:$fw\WPF\WindowsBase.dll", "/r:$fw\WPF\UIAutomationClient.dll", "/r:$fw\WPF\UIAutomationTypes.dll",
  "/r:$fw\WPF\UIAutomationProvider.dll",
  "/r:$md\Windows.Foundation.winmd", "/r:$md\Windows.Media.winmd", "/r:$md\Windows.Storage.winmd"
)
$resources = @(
    '/resource:Bar.xaml,Bar.xaml', '/resource:Dock.xaml,Dock.xaml',
    '/resource:Dock.html,Dock.html', '/resource:..\LICENSE,MusicBar.LICENSE.txt'
)
$sources = @(
    'ProductInfo.cs', 'MusicBar.cs', 'DesktopOptions.cs', 'Placement.cs', 'MediaBridge.cs', 'AudioMixer.cs', 'LikeBridge.cs', 'LikeAction.cs',
    'DashboardLayout.cs', 'PageEditor.cs', 'DockApp.cs', 'DockTray.cs', 'DockServer.cs', 'DockStats.cs', 'DockUsb.cs', 'DockWindowsPhones.cs'
)
$options = @('/target:winexe', '/main:MusicBar.DockApp')
if ($Test) {
    $options = @('/target:exe', '/main:MusicBar.DockCheck')
    $sources += 'DockCheck.cs'
}
Push-Location -LiteralPath (Join-Path $PSScriptRoot 'src')
try {
    & "$fw\csc.exe" /nologo @options /platform:x64 /optimize+ /codepage:65001 /win32manifest:app.manifest /win32icon:MusicBar.ico "/out:$Destination" @resources @refs @sources
    if ($LASTEXITCODE -ne 0) { throw 'MusicBar build failed.' }
    Get-Item -LiteralPath $Destination | Select-Object Name,Length
} finally {
    Pop-Location
}
