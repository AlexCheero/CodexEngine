# Packs the game for players into Export/: Export.ps1 [-Version x.y.z] [-DotNet <dotnet.exe>] (the engine's Docs/Export.md)
param([string]$Version, [string]$DotNet)
$ErrorActionPreference = 'Stop'
$engine = & (Join-Path $PSScriptRoot 'Engine.ps1')
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'codex.local.props')) { Write-Warning "This is packed with the linked engine in $engine, not with the one the game pins. For a release: codex unlink" }
$DotNet = & (Join-Path $engine 'Tools/FindDotNet.ps1') -DotNet $DotNet
$more = @(if ($Version) { '--version', $Version })
& $DotNet run --project (Join-Path $engine 'Tools/Export/CodexEngine.ExportTool.csproj') -c Release -p:NuGetAudit=false -- --project $PSScriptRoot --dotnet $DotNet @more
exit $LASTEXITCODE
