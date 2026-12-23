# Builds the game and starts it: Run.ps1 [arguments of the game...]
param([Parameter(ValueFromRemainingArguments)][string[]]$GameArguments)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Build.ps1')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $PSScriptRoot 'Client/bin/Release/net10.0/win-x64/CodexGame.exe') @GameArguments
