# Builds the engine. Needs nothing installed: see FindDotNet.ps1.
#   Build.ps1 [-Configuration Release|Debug] [-DotNet <dotnet.exe>]
param([string]$Configuration = 'Release', [string]$DotNet)
$ErrorActionPreference = 'Stop'
$engine = Split-Path -Parent $PSScriptRoot
$DotNet = & (Join-Path $PSScriptRoot 'FindDotNet.ps1') -DotNet $DotNet
& $DotNet build (Join-Path $engine 'CodexEngine.sln') -c $Configuration -p:NuGetAudit=false --nologo -v q
exit $LASTEXITCODE
