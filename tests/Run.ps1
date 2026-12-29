$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$driver = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\DockUsb.cs'
$bin = Join-Path $PSScriptRoot 'test-bin'
New-Item -ItemType Directory -Path $bin -Force | Out-Null
Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler /nologo /codepage:65001 /target:exe /platform:x64 '/out:test-bin\adb.exe' 'Stub.cs'
    if ($LASTEXITCODE -ne 0) { throw 'Mock compilation failed' }
    & $compiler /nologo /codepage:65001 /target:exe /platform:x64 '/out:test-bin\PickerTests.exe' 'PickerTests.cs' $driver
    if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed' }
    & (Join-Path $bin 'PickerTests.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Phone picker test failed' }
    $fw = Split-Path -Parent $compiler
    & $compiler /nologo /target:exe /platform:x64 /codepage:65001 "/r:$fw\Accessibility.dll" "/r:$fw\System.Windows.Forms.dll" "/r:$fw\System.Drawing.dll" '/out:test-bin\LikeTests.exe' 'LikeTests.cs' '..\src\LikeBridge.cs'
    if ($LASTEXITCODE -ne 0) { throw 'Like test compilation failed' }
    & (Join-Path $bin 'LikeTests.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Like tests failed' }
    & $compiler /nologo /target:exe /platform:x64 /codepage:65001 "/r:$fw\System.Drawing.dll" "/r:$fw\WPF\WindowsBase.dll" "/r:$fw\WPF\UIAutomationClient.dll" "/r:$fw\WPF\UIAutomationTypes.dll" '/out:test-bin\PlacementTests.exe' 'PlacementTests.cs' '..\src\Placement.cs'
    if ($LASTEXITCODE -ne 0) { throw 'Placement test compilation failed' }
    & (Join-Path $bin 'PlacementTests.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Taskbar placement test failed' }
} finally {
    Pop-Location
}
