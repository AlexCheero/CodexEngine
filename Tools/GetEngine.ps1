# Gets the engine a game pins, its submodule, for a game that was cloned without it: GetEngine.ps1 -Project <the game's folder>.
# Installs git if there is none (EnsureGit.ps1). Called by the launcher.
param([Parameter(Mandatory)][string]$Project)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'EnsureGit.ps1')
Write-Host "Getting the engine of $Project. The first time takes some minutes..."
& git -C $Project submodule update --init --recursive
exit $LASTEXITCODE
