# Builds CodexLauncher.exe, the window that opens games in the editor (Docs/Editor.md, "The launcher"), into <engine>/Launcher and starts it.
# Needs nothing installed: see FindDotNet.ps1. Afterwards the program can be started by itself; run this again when the engine changed it.
#   Launcher.ps1 [-NoOpen] [-DotNet <dotnet.exe>]
param([switch]$NoOpen, [string]$DotNet)
$ErrorActionPreference = 'Stop'
$engine = Split-Path -Parent $PSScriptRoot
$DotNet = & (Join-Path $PSScriptRoot 'FindDotNet.ps1') -DotNet $DotNet
$out = Join-Path $engine 'Launcher'
& $DotNet publish (Join-Path $PSScriptRoot 'Launcher/CodexEngine.Launcher.csproj') -c Release -o $out -p:NuGetAudit=false --nologo -v q -clp:ErrorsOnly
if ($LASTEXITCODE -ne 0) { Write-Host "`nThe launcher did not build. If it is open, close it first."; exit $LASTEXITCODE }
$program = Join-Path $out 'CodexLauncher.exe'
Write-Host $program
if (-not $NoOpen) { Start-Process -FilePath $program -WorkingDirectory $out }
exit 0
