# Builds the game: Build.ps1 [-Configuration Release|Debug] [-DotNet <dotnet.exe>]. Needs nothing installed (FindDotNet.ps1).
param([string]$Configuration = 'Release', [string]$DotNet)
$ErrorActionPreference = 'Stop'
$engine = & (Join-Path $PSScriptRoot 'Engine.ps1')
$DotNet = & (Join-Path $engine 'Tools/FindDotNet.ps1') -DotNet $DotNet
& $DotNet build (Join-Path $PSScriptRoot 'Client/CodexGame.csproj') -c $Configuration -p:NuGetAudit=false --nologo -v q
exit $LASTEXITCODE
