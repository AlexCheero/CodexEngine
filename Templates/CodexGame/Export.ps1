# Packs the game for players into Export/: Export.ps1 [-Version x.y.z] [-DotNet <dotnet.exe>] (the engine's Docs/Export.md)
param([string]$Version, [string]$DotNet)
$ErrorActionPreference = 'Stop'
$DotNet = & (Join-Path $PSScriptRoot '@ENGINE@Tools/FindDotNet.ps1') -DotNet $DotNet
$more = @(if ($Version) { '--version', $Version })
& $DotNet run --project (Join-Path $PSScriptRoot '@ENGINE@Tools/Export/CodexEngine.ExportTool.csproj') -c Release -p:NuGetAudit=false -- --project $PSScriptRoot --dotnet $DotNet @more
exit $LASTEXITCODE
