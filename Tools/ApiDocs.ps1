# Writes the engine's public API with its comments to artifacts/api, as Markdown (Docs/Packages.md).
#   ApiDocs.ps1 [-Out <folder>] [-DotNet <dotnet.exe>]
param([string]$Out, [string]$DotNet)
$ErrorActionPreference = 'Stop'
if ($env:OS -eq 'Windows_NT') { $DotNet = & (Join-Path $PSScriptRoot 'FindDotNet.ps1') -DotNet $DotNet } elseif (!$DotNet) { $DotNet = 'dotnet' }
$more = @(if ($Out) { '--out', $Out })
& $DotNet run --project (Join-Path $PSScriptRoot 'ApiDocs/CodexEngine.ApiDocs.csproj') -c Release -p:NuGetAudit=false -p:CodexDocs=true -- @more
exit $LASTEXITCODE
