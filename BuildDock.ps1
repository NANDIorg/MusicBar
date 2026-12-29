# Compatibility entry point for older build commands. Dock is part of MusicBar.exe.
param([string]$Destination, [switch]$Test)
& (Join-Path $PSScriptRoot 'Build.ps1') @PSBoundParameters
