# Builds what the editor needs and opens the game in it: Edit.ps1 [arguments of the editor...]
param([Parameter(ValueFromRemainingArguments)][string[]]$EditorArguments)
$engine = & (Join-Path $PSScriptRoot 'Engine.ps1')
& (Join-Path $engine 'Tools/EditProject.ps1') -Project $PSScriptRoot @EditorArguments
exit $LASTEXITCODE
