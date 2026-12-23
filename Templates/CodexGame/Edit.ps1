# Builds what the editor needs and opens the game in it: Edit.ps1 [arguments of the editor...]
param([Parameter(ValueFromRemainingArguments)][string[]]$EditorArguments)
& (Join-Path $PSScriptRoot '@ENGINE@Tools/EditProject.ps1') -Project $PSScriptRoot @EditorArguments
exit $LASTEXITCODE
