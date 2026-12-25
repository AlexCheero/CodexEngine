# The games of this PC and their engine: codex games, link, check, update, publish ... (Docs/GameLayout.md). Without words it says them all.
# Needs nothing installed but git: see FindDotNet.ps1.
$ErrorActionPreference = 'Stop'
$dotNet = & (Join-Path $PSScriptRoot 'FindDotNet.ps1')
$words = $args
& $dotNet run --project (Join-Path $PSScriptRoot 'Codex/CodexEngine.CodexTool.csproj') -c Release -p:NuGetAudit=false -v q -- @words
exit $LASTEXITCODE
